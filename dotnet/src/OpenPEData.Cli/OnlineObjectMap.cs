using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Cli;

/// <summary>
/// Read-only map of the object model of a CPU:
///   objmap [outdir] --phases a,b,… [--samples n] [--per-class n] [--full hex,hex] [--hidden-max id] [--meta-max hex]
/// Phases (state is kept in outdir/objects.json and meta.json, so phases can run one after another):
///   tree     recursive Explore of ASRoot (RID 1) with names → object tree
///   sweep    non-recursive Explore of RIDs 0..0x3FF, 0xFE00..0xFFFF and every NativeObjects.* id → objects outside the tree
///   meta     Explore (all attributes) of every RID 0..--meta-max → the CPU's own type system (meta.json)
///   areas    probe of high RID area words (0x8800..0x8BFF and every known one) for objects outside the tree
///   attrs    non-recursive Explore with an empty attribute list per object → all browsable attributes
///   defined  GetMultiVariables of every attribute the class declares (needs classdefs.json in outdir)
///   hidden   GetVarSubStreamed per attribute id of the meta model (one object per class) and of every id on --full objects
///   probe    raw GetMultiVariables response for --obj/--ids (debugging)
/// Only Explore, GetMultiVariables and GetVarSubStreamed are sent; nothing is written to the CPU. The operating
/// state is checked after every phase and the run stops if the CPU is not in RUN.
/// Output: objects.json, meta.json, tree.txt, classes.md, blobs/ (raw and inflated blobs), errors.txt (log).
/// </summary>
static class OnlineObjectMap
{
    sealed class AttrRec
    {
        public uint Id;
        public string Name = "";
        public string Type = "";
        public string Value = "";
        public string RawHex = "";
        public int RawLength;
        public string Source = "";     // explore | defined | hidden
    }

    sealed class ObjRec
    {
        public uint RelId;
        public uint ClassId;
        public uint ClassFlags;
        public uint Aid;
        public uint? Parent;
        public string Name = "";
        public string Found = "";      // tree | sweep | sweep-child | meta | area
        public int Depth;
        public List<uint> Children = new();
        public SortedDictionary<uint, AttrRec> Attributes = new();
        public SortedDictionary<uint, string> Relations = new();
        public SortedDictionary<uint, ulong> HiddenErrors = new();   // declared attribute → read error
        public string? Error;
        public bool HiddenScanned;
    }

    private static Dictionary<uint, string> _names = new();
    private static string N(uint id) => _names.TryGetValue(id, out var n) ? n : "";
    private static string Nn(uint id) => _names.TryGetValue(id, out var n) ? $"{id} ({n})" : id.ToString();

    public static async Task<int> RunAsync(string[] args)
    {
        string host = args[1];
        string outDir = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : "objmap_" + string.Join("_", host.Split(Path.GetInvalidFileNameChars()));
        string Opt(string name, string def) => Array.IndexOf(args, name) is int i and > 0 && i + 1 < args.Length ? args[i + 1] : def;
        var phases = Opt("--phases", "tree,sweep,attrs,hidden").Split(',').ToHashSet();
        int samples = int.Parse(Opt("--samples", "2"));
        uint hiddenMax = uint.Parse(Opt("--hidden-max", "12000"));
        int perRequest = int.Parse(Opt("--batch", "50"));
        string namesFile = Path.Combine(OnlineTools.DictionaryFolder, "id-names.tsv");
        if (File.Exists(namesFile))
            foreach (var line in File.ReadAllLines(namesFile))
                if (line.Split('\t') is [var a, var b] && uint.TryParse(a, out uint id)) _names.TryAdd(id, b);
        var decomp = OnlineTools.Dictionaries;
        bool verbose = args.Contains("--verbose");
        // the CPU's own names (meta model) win over the built-in table
        if (File.Exists(Path.Combine(outDir, "meta.json")))
            foreach (var m in JsonSerializer.Deserialize<List<ObjRec>>(File.ReadAllText(Path.Combine(outDir, "meta.json")), JsonOpts)!)
                if (m.Name.Length > 0) _names[m.RelId] = m.Name;
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(Path.Combine(outDir, "blobs"));
        var log = new StreamWriter(Path.Combine(outDir, "errors.txt"), append: true) { AutoFlush = true };
        void Log(string s) { Console.WriteLine(s); log.WriteLine($"{DateTime.Now:HH:mm:ss} {s}"); }

        // existing state (allows running phases one after another)
        string jsonPath = Path.Combine(outDir, "objects.json");
        var objs = File.Exists(jsonPath)
            ? JsonSerializer.Deserialize<List<ObjRec>>(File.ReadAllText(jsonPath), JsonOpts)!.ToDictionary(o => o.RelId)
            : new Dictionary<uint, ObjRec>();

        using var cts = new CancellationTokenSource(TimeSpan.FromHours(3));
        var ct = cts.Token;
        S7CommPlusClient client = await ConnectAsync(host, ct);
        async Task<T> Retry<T>(Func<S7CommPlusClient, Task<T>> f)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return await f(client); }
                catch (Exception ex) when (attempt < 2 && ex is IOException or TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException)
                {
                    Log($"  connection problem ({ex.GetType().Name}: {ex.Message}), reconnecting");
                    try { client.Dispose(); } catch { }
                    await Task.Delay(2000, ct);
                    client = await ConnectAsync(host, ct);
                }
            }
        }
        async Task CheckCpu(string when)
        {
            var (raw, text) = await Retry(c => c.ReadOperatingStateAsync(ct));
            Log($"[{when}] CPU operating state: {text} ({raw})");
            if (raw != 8) throw new InvalidOperationException($"CPU is not in RUN after {when} — stopping the exploration");
        }
        void Save() => File.WriteAllText(jsonPath, JsonSerializer.Serialize(objs.Values.OrderBy(o => o.RelId).ToList(), JsonOpts));

        await CheckCpu("start");

        if (phases.Contains("probe"))
        {
            // objmap <host> <dir> --phases probe --obj <hex> --ids a,b,c : raw GetMultiVariables (link id) response
            uint obj = Convert.ToUInt32(Opt("--obj", "34"), 16);
            var ids = Opt("--ids", "2171").Split(',').Select(uint.Parse).ToList();
            var res = await client.ReadAttributesDetailedAsync(obj, ids, ct);
            Console.WriteLine($"rv=0x{res.ReturnValue:X} resp={Convert.ToHexString(res.Response)}");
            foreach (var kv in res.Values) Console.WriteLine($"  {kv.Key} = {TypeName(kv.Value)} {Render(kv.Value, 300)}");
            foreach (var kv in res.Errors) Console.WriteLine($"  {kv.Key} error 0x{kv.Value:X}");
            try { await client.CloseSessionAsync(ct); } catch { }
            client.Dispose();
            return 0;
        }

        if (phases.Contains("tree"))
        {
            var (rv, tree, raw, err) = await Retry(c => c.ExploreRawAsync(1, 0, new uint[] { 233 }, true, ct));
            File.WriteAllBytes(Path.Combine(outDir, "explore-asroot.bin"), raw);
            Log($"tree: rv=0x{rv:X} {tree.Count} roots, {raw.Length} bytes{(err is null ? "" : ", decode error " + err)}");
            void Add(PObject o, uint? parent, int depth)
            {
                var rec = objs.TryGetValue(o.RelationId, out var e) ? e : objs[o.RelationId] = new ObjRec { RelId = o.RelationId };
                rec.ClassId = o.ClassId; rec.ClassFlags = o.ClassFlags; rec.Aid = o.AttributeId; rec.Parent = parent; rec.Depth = depth;
                rec.Found = "tree";
                if (o.Attributes.TryGetValue(233, out var nm) && nm.Scalar is string s) rec.Name = s;
                rec.Children = o.Children.Select(c => c.RelationId).ToList();
                foreach (var c in o.Children) Add(c, o.RelationId, depth + 1);
            }
            foreach (var o in tree) Add(o, null, 0);
            Log($"tree: {objs.Count} objects");
            Save();
        }

        if (phases.Contains("sweep"))
        {
            var rids = new SortedSet<uint>();
            for (uint r = 0; r <= 0x3FF; r++) rids.Add(r);
            for (uint r = 0xFE00; r <= 0xFFFF; r++) rids.Add(r);
            foreach (var kv in _names) if (kv.Value.StartsWith("NativeObjects.")) rids.Add(kv.Key);
            int found = 0;
            foreach (uint rid in rids)
            {
                if (objs.ContainsKey(rid)) continue;
                var (rv, list, _, err) = await Retry(c => c.ExploreRawAsync(rid, 0, new uint[] { 233 }, false, ct));
                if (unchecked((long)rv) < 0 || list.Count == 0) continue;
                foreach (var o in list)
                {
                    if (objs.ContainsKey(o.RelationId)) continue;
                    objs[o.RelationId] = new ObjRec
                    {
                        RelId = o.RelationId, ClassId = o.ClassId, ClassFlags = o.ClassFlags, Aid = o.AttributeId, Found = "sweep",
                        Name = o.Attributes.TryGetValue(233, out var nm) && nm.Scalar is string s ? s : "",
                    };
                    found++;
                    Log($"sweep: 0x{o.RelationId:X8} class {Nn(o.ClassId)} \"{objs[o.RelationId].Name}\"{(err is null ? "" : " " + err)}");
                }
            }
            // children of swept objects (recursive, names only)
            foreach (var rec in objs.Values.Where(o => o.Found == "sweep").ToList())
            {
                var (rv, list, _, _) = await Retry(c => c.ExploreRawAsync(rec.RelId, 0, new uint[] { 233 }, true, ct));
                if (unchecked((long)rv) < 0) continue;
                void AddSub(PObject o, uint? parent, int depth)
                {
                    if (!objs.TryGetValue(o.RelationId, out var r2))
                    {
                        r2 = objs[o.RelationId] = new ObjRec
                        {
                            RelId = o.RelationId, ClassId = o.ClassId, ClassFlags = o.ClassFlags, Aid = o.AttributeId, Found = "sweep-child",
                            Parent = parent, Depth = depth, Name = o.Attributes.TryGetValue(233, out var nm) && nm.Scalar is string s ? s : "",
                        };
                        found++;
                    }
                    if (o.Children.Count > 0) r2.Children = o.Children.Select(c => c.RelationId).ToList();
                    foreach (var c in o.Children) AddSub(c, o.RelationId, depth + 1);
                }
                foreach (var o in list) AddSub(o, null, 0);
            }
            Log($"sweep: {found} objects outside the ASRoot tree");
            Save();
            await CheckCpu("sweep");
        }

        if (phases.Contains("meta"))
        {
            // The CPU describes its own type system: every class, attribute, composition and enum is an
            // object whose RID equals its id. Sweep the id range and read all attributes of each.
            uint metaMax = Convert.ToUInt32(Opt("--meta-max", "0x10000"), 16);
            string metaPath = Path.Combine(outDir, "meta.json");
            var meta = File.Exists(metaPath)
                ? JsonSerializer.Deserialize<List<ObjRec>>(File.ReadAllText(metaPath), JsonOpts)!.ToDictionary(o => o.RelId)
                : new Dictionary<uint, ObjRec>();
            uint start = meta.Count > 0 ? meta.Keys.Max() + 1 : 0;
            if (Opt("--meta-from", "") is { Length: > 0 } mf) start = Convert.ToUInt32(mf, 16);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (uint rid = start; rid < metaMax; rid++)
            {
                var (rv, list, raw, err) = await Retry(c => c.ExploreRawAsync(rid, 0, Array.Empty<uint>(), false, ct));
                if (unchecked((long)rv) >= 0 && list.Count > 0)
                {
                    var o = list[0];
                    var rec = new ObjRec
                    {
                        RelId = o.RelationId, ClassId = o.ClassId, ClassFlags = o.ClassFlags, Aid = o.AttributeId, Found = "meta",
                        Name = o.Attributes.TryGetValue(233, out var nm) && nm.Scalar is string s ? s : "", Error = err,
                    };
                    foreach (var kv in o.Attributes)
                        rec.Attributes[kv.Key] = MakeAttr(kv.Key, kv.Value, o.AttributeRaw[kv.Key], "explore", rec.RelId, outDir, decomp);
                    foreach (var rl in o.Relations) rec.Relations[rl.Key] = $"0x{rl.Value:X8}";
                    meta[rid] = rec;
                }
                if (rid % 4096 == 4095)
                {
                    File.WriteAllText(metaPath, JsonSerializer.Serialize(meta.Values.OrderBy(o => o.RelId).ToList(), JsonOpts));
                    Log($"meta: up to 0x{rid:X5}, {meta.Count} objects, {sw.Elapsed.TotalSeconds:0}s");
                    await CheckCpu($"meta 0x{rid:X}");
                }
            }
            // parents: recursive name-only explore of every type package
            foreach (var pkg in meta.Values.Where(m => m.ClassId == 215).ToList())
            {
                var (rv, list, _, _) = await Retry(c => c.ExploreRawAsync(pkg.RelId, 0, new uint[] { 233 }, true, ct));
                void Link(PObject o, uint? parent)
                {
                    if (meta.TryGetValue(o.RelationId, out var m))
                    {
                        if (parent is uint p && m.Parent is null) m.Parent = p;
                        if (o.Children.Count > 0) m.Children = o.Children.Select(c => c.RelationId).ToList();
                    }
                    foreach (var c in o.Children) Link(c, o.RelationId);
                }
                foreach (var o in list) Link(o, null);
            }
            File.WriteAllText(metaPath, JsonSerializer.Serialize(meta.Values.OrderBy(o => o.RelId).ToList(), JsonOpts));
            Log($"meta: {meta.Count} objects below 0x{metaMax:X}");
            await CheckCpu("meta");
        }

        if (phases.Contains("areas"))
        {
            // High RID areas (high word = area, e.g. 0x8A0E DBs): probe typical low words in every
            // area word 0x8800..0x8BFF plus the areas seen so far, and widen the search where hits occur.
            var words = new SortedSet<uint>();
            for (uint hw = 0x8800; hw <= 0x8BFF; hw++) words.Add(hw);
            foreach (var o in objs.Values) if (o.RelId > 0xFFFF) words.Add(o.RelId >> 16);
            uint[] lows = { 0, 1, 2, 3, 0x10, 0x20, 0x64, 0x100, 0x101, 0x407, 0x409, 0xFFF, 0x1000, 0x1F00, 0xE000, 0xFFFF };
            int found = 0;
            foreach (uint hw in words)
            {
                bool hit = false;
                async Task<bool> Probe(uint rid)
                {
                    if (objs.ContainsKey(rid)) return true;
                    var (rv, list, _, _) = await Retry(c => c.ExploreRawAsync(rid, 0, new uint[] { 233 }, false, ct));
                    if (unchecked((long)rv) < 0 || list.Count == 0) return false;
                    var o = list[0];
                    objs[o.RelationId] = new ObjRec
                    {
                        RelId = o.RelationId, ClassId = o.ClassId, ClassFlags = o.ClassFlags, Aid = o.AttributeId, Found = "area",
                        Name = o.Attributes.TryGetValue(233, out var nm) && nm.Scalar is string s ? s : "",
                    };
                    found++;
                    Log($"areas: 0x{o.RelationId:X8} class {Nn(o.ClassId)} \"{objs[o.RelationId].Name}\"");
                    return true;
                }
                foreach (uint lw in lows) hit |= await Probe(hw << 16 | lw);
                if (hit || objs.Keys.Any(k => k >> 16 == hw))
                    for (uint lw = 0; lw <= 0x3FF; lw++) await Probe(hw << 16 | lw);
            }
            Log($"areas: {found} new objects");
            Save();
            await CheckCpu("areas");
        }

        if (phases.Contains("attrs"))
        {
            int n = 0;
            foreach (var rec in objs.Values.OrderBy(o => o.RelId))
            {
                if (rec.Attributes.Values.Any(a => a.Source == "explore") && rec.Error is null) continue;
                rec.Error = null;
                var (rv, list, raw, err) = await Retry(c => c.ExploreRawAsync(rec.RelId, 0, Array.Empty<uint>(), false, ct));
                if (unchecked((long)rv) < 0) { rec.Error = $"explore rv=0x{rv:X}"; continue; }
                if (err is not null)
                {
                    rec.Error = "explore decode: " + err;
                    File.WriteAllBytes(Path.Combine(outDir, "blobs", $"{rec.RelId:X8}_explore.bin"), raw);
                    Log($"attrs: 0x{rec.RelId:X8} {err}");
                }
                var o = list.FirstOrDefault(x => x.RelationId == rec.RelId) ?? list.FirstOrDefault();
                if (o is null) continue;
                foreach (var kv in o.Attributes)
                    rec.Attributes[kv.Key] = MakeAttr(kv.Key, kv.Value, o.AttributeRaw[kv.Key], "explore", rec.RelId, outDir, decomp);
                foreach (var rl in o.Relations) rec.Relations[rl.Key] = $"0x{rl.Value:X8}";
                if (++n % 50 == 0) { Console.WriteLine($"attrs: {n} objects"); Save(); }
            }
            Log($"attrs: {n} objects read");
            Save();
            await CheckCpu("attrs");
        }

        if (phases.Contains("defined"))
        {
            // Read every attribute the CPU's own class definitions declare (classdefs.json), for
            // every instance object: Explore only lists some of them.
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "classdefs.json")));
            var all = doc.RootElement.GetProperty("allAttributes");
            int maxPerClass = int.Parse(Opt("--per-class", "1000000"));
            var perClass = new Dictionary<uint, int>();
            int n = 0;
            foreach (var rec in objs.Values.OrderBy(o => o.RelId))
            {
                if (IsMetaClass(rec.ClassId)) continue; // meta objects
                if (!all.TryGetProperty(rec.ClassId.ToString(), out var defs)) continue;
                if ((perClass[rec.ClassId] = perClass.GetValueOrDefault(rec.ClassId) + 1) > maxPerClass) continue;
                var ids = defs.EnumerateArray().Select(e => e.GetProperty("aid").GetUInt32())
                    .Where(a => a != 0 && !rec.HiddenErrors.ContainsKey(a) && !(rec.Attributes.TryGetValue(a, out var have) && have.Type != "undecoded"))
                    .Distinct().ToList();
                if (ids.Count == 0) continue;
                var queue = new Queue<List<uint>>();
                for (int i = 0; i < ids.Count; i += perRequest) queue.Enqueue(ids.Skip(i).Take(perRequest).ToList());
                int added = 0;
                while (queue.Count > 0)
                {
                    var batch = queue.Dequeue();
                    AttributeReadResult res;
                    try { res = await Retry(c => c.ReadAttributesDetailedAsync(rec.RelId, batch, ct)); }
                    catch (Exception ex) { Log($"defined: 0x{rec.RelId:X8} {ex.GetType().Name} {ex.Message}"); continue; }
                    if (unchecked((long)res.ReturnValue) < 0)
                    {
                        if (batch.Count > 1) foreach (var half in batch.Chunk(Math.Max(1, batch.Count / 2))) queue.Enqueue(half.ToList());
                        else rec.HiddenErrors[batch[0]] = res.ReturnValue;
                        continue;
                    }
                    foreach (var kv in res.Values)
                    {
                        rec.Attributes[kv.Key] = MakeAttr(kv.Key, kv.Value, res.Raw[kv.Key], "defined", rec.RelId, outDir, decomp);
                        added++;
                    }
                    foreach (var e in res.Errors) rec.HiddenErrors[e.Key] = e.Value;
                    if (res.DecodeErrorAttribute is uint bad)
                    {
                        rec.Attributes[bad] = new AttrRec
                        {
                            Id = bad, Name = N(bad), Type = "undecoded", Value = res.DecodeError ?? "", Source = "defined",
                            RawHex = Convert.ToHexString(res.Raw[bad]), RawLength = res.Raw[bad].Length,
                        };
                        foreach (var rest in batch.Skip(batch.IndexOf(bad) + 1)) queue.Enqueue(new List<uint> { rest });
                    }
                }
                if (++n % 25 == 0) { Log($"defined: {n} objects"); Save(); await CheckCpu("defined"); }
                if (added > 0 && verbose) Log($"defined: 0x{rec.RelId:X8} +{added}");
            }
            Save();
            Log($"defined: {n} objects");
            await CheckCpu("defined");
        }

        if (phases.Contains("hidden"))
        {
            // Attributes an object answers to although its class does not declare them. GetMultiVariables
            // fails as a whole when one id is invalid and Explore omits non-browsable attributes, so this
            // reads one id per GetVarSubStreamed. Candidates: every attribute id of the meta model; for the
            // objects in --full (hex list) every id 1..--hidden-max.
            var metaAids = new SortedSet<uint>();
            string metaPath = Path.Combine(outDir, "meta.json");
            foreach (var m in JsonSerializer.Deserialize<List<ObjRec>>(File.ReadAllText(metaPath), JsonOpts)!)
                if (m.ClassId is >= 544 and <= 573 or 205 or 204) metaAids.Add(m.RelId);
            var full = Opt("--full", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Convert.ToUInt32(x, 16)).ToHashSet();
            var targets = objs.Values.Where(o => !IsMetaClass(o.ClassId)).GroupBy(o => o.ClassId)
                .SelectMany(g => g.OrderBy(o => o.RelId).Take(samples)).Concat(objs.Values.Where(o => full.Contains(o.RelId))).Distinct().ToList();
            foreach (var rec in targets.OrderBy(o => o.RelId))
            {
                bool isFull = full.Contains(rec.RelId);
                if (rec.HiddenScanned && !isFull) continue;
                IEnumerable<uint> cand = isFull ? Enumerable.Range(1, (int)hiddenMax).Select(i => (uint)i) : metaAids;
                int added = 0, tried = 0;
                foreach (uint a in cand)
                {
                    if (rec.Attributes.ContainsKey(a) || a > 0xFFFF) continue;   // GetVarSubStreamed addresses 16-bit ids
                    tried++;
                    ulong rv; PValue? pv;
                    try { (rv, pv) = await Retry(c => c.GetVarSubStreamedAsync(rec.RelId, (ushort)a, ct)); }
                    catch (NotSupportedException) { continue; }   // a value that cannot be decoded yet
                    if (unchecked((long)rv) < 0 || pv is null) continue;
                    rec.Attributes[a] = MakeAttr(a, pv, Array.Empty<byte>(), "hidden", rec.RelId, outDir, decomp);
                    added++;
                    Log($"hidden: 0x{rec.RelId:X8} class {Nn(rec.ClassId)} attr {Nn(a)} = {Render(pv, 120)}");
                }
                rec.HiddenScanned = true;
                Log($"hidden: 0x{rec.RelId:X8} class {Nn(rec.ClassId)} \"{rec.Name}\": {tried} ids tried, +{added}");
                Save();
                await CheckCpu($"hidden 0x{rec.RelId:X}");
            }
        }
        try { await client.CloseSessionAsync(ct); } catch { }
        client.Dispose();
        WriteReports(objs, outDir);
        Log($"done: {objs.Count} objects, report in {outDir}");
        return 0;
    }

    /// <summary>Classes of the meta model (type definitions); their objects are covered by the meta sweep.</summary>
    private static bool IsMetaClass(uint c) => c is >= 202 and <= 205 or 214 or 215 or 216 or >= 389 and <= 391 or 511 or >= 544 and <= 573 or 1394;

    private static async Task<S7CommPlusClient> ConnectAsync(string host, CancellationToken ct)
    {
        var c = new S7CommPlusClient();
        await c.ConnectAsync(host, ct: ct);
        await c.CreateSessionAsync(ct);
        await c.SessionSetupAsync(ct);
        return c;
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, IncludeFields = true };

    private static AttrRec MakeAttr(uint id, PValue v, byte[] raw, string source, uint relId, string outDir, BlobDecompressor decomp)
    {
        var a = new AttrRec
        {
            Id = id, Name = N(id), Source = source, Type = TypeName(v), Value = Render(v, 2000),
            RawLength = raw.Length, RawHex = Convert.ToHexString(raw.AsSpan(0, Math.Min(raw.Length, 4096))),
        };
        // blobs: save, and decompress zlib ones
        foreach (var (blob, idx) in Blobs(v).Select((b, i) => (b, i)))
        {
            if (blob.Length < 64) continue;
            string baseName = Path.Combine(outDir, "blobs", $"{relId:X8}_{id}_{idx}");
            File.WriteAllBytes(baseName + ".bin", blob);
            if (BlobDecompressor.FindZlibStart(blob) >= 0)
            {
                try
                {
                    var data = decomp.Decompress(blob);
                    bool text = data.Take(256).All(b => b >= 9 || b == 0);
                    File.WriteAllBytes(baseName + (text && data.Length > 0 && data[0] == '<' ? ".xml" : ".inflated"), data);
                    a.Value += $" [zlib → {data.Length} B]";
                }
                catch (Exception ex) { a.Value += $" [zlib: {ex.Message}]"; }
            }
        }
        return a;
    }

    private static IEnumerable<byte[]> Blobs(PValue v)
    {
        if (v.Scalar is byte[] b) yield return b;
        if (v.Items is { } items) foreach (var x in items) if (x is byte[] bb) yield return bb;
        if (v.Members is { } m) foreach (var mv in m.Values) foreach (var bb in Blobs(mv)) yield return bb;
    }

    private static string TypeName(PValue v) =>
        v.Members is not null ? $"Struct 0x{v.StructId:X}" :
        v.SparseKeys is not null ? $"{v.Datatype} sparse[{v.Items!.Count}]" :
        v.Items is not null ? $"{v.Datatype}[{v.Items.Count}]" : v.Datatype.ToString();

    internal static string Render(PValue v, int max)
    {
        string s;
        if (v.Members is { } members)
            s = "{" + string.Join(", ", members.Select(m => $"{Nm(m.Key)}={Render(m.Value, max)}")) + "}";
        else if (v.Items is { } items)
            s = "[" + string.Join(", ", items.Select((x, i) => (v.SparseKeys is { } k ? k[i] + ":" : "") + Scalar(x, v.Datatype))) + "]";
        else s = Scalar(v.Scalar, v.Datatype);
        return s.Length > max ? s[..max] + "…" : s;
    }

    // member ids below 200 are positional (e.g. the TypeSafeBLOB struct 1533), not attribute ids
    private static string Nm(uint id) => id >= 200 && _names.TryGetValue(id, out var n) ? $"{id}:{n}" : id.ToString();

    private static string Scalar(object? x, S7Datatype dt) => x switch
    {
        null => "null",
        byte[] b => $"blob[{b.Length}]:{Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 64)))}{(b.Length > 64 ? "…" : "")}",
        string s => "\"" + s.Replace("\"", "\\\"") + "\"",
        ulong u when dt == S7Datatype.Timestamp => u == 0 ? "0" : $"{DateTime.UnixEpoch.AddTicks((long)(u / 100)):yyyy-MM-dd HH:mm:ss.fff}Z",
        uint u when dt is S7Datatype.RID or S7Datatype.DWord => $"0x{u:X8}",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => x.ToString() ?? "",
    };

    // ---- reports ----------------------------------------------------------------------------------

    private static void WriteReports(Dictionary<uint, ObjRec> objs, string outDir)
    {
        // tree
        var sb = new StringBuilder();
        void Line(ObjRec o, int depth)
        {
            sb.Append(new string(' ', depth * 2)).Append($"0x{o.RelId:X8} class {Nn(o.ClassId)} flags {o.ClassFlags}")
              .Append(o.Aid != 0 ? $" aid {Nn(o.Aid)}" : "").Append(o.Name.Length > 0 ? $" \"{o.Name}\"" : "")
              .Append($" [{o.Attributes.Count} attrs]").AppendLine();
            foreach (var c in o.Children) if (objs.TryGetValue(c, out var co)) Line(co, depth + 1);
        }
        foreach (var root in objs.Values.Where(o => o.Parent is null || !objs.ContainsKey(o.Parent.Value)).OrderBy(o => o.RelId)) Line(root, 0);
        File.WriteAllText(Path.Combine(outDir, "tree.txt"), sb.ToString());

        // classes
        sb.Clear();
        sb.AppendLine("# Classes").AppendLine();
        foreach (var g in objs.Values.GroupBy(o => o.ClassId).OrderBy(g => g.Key))
        {
            var list = g.OrderBy(o => o.RelId).ToList();
            sb.AppendLine($"## Class {g.Key} {N(g.Key)}").AppendLine();
            sb.AppendLine($"{list.Count} object(s): " + string.Join(", ", list.Take(12).Select(o => $"0x{o.RelId:X8}{(o.Name.Length > 0 ? $" \"{o.Name}\"" : "")}")) + (list.Count > 12 ? ", …" : "")).AppendLine();
            var attrIds = list.SelectMany(o => o.Attributes.Keys).Distinct().OrderBy(x => x).ToList();
            if (attrIds.Count == 0) { sb.AppendLine(); continue; }
            sb.AppendLine("| Attr | Name | Src | Type | Example (first object that has it) |").AppendLine("|---:|---|---|---|---|");
            foreach (uint id in attrIds)
            {
                var a = list.First(o => o.Attributes.ContainsKey(id)).Attributes[id];
                string val = a.Value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
                if (val.Length > 160) val = val[..160] + "…";
                sb.AppendLine($"| {id} | {a.Name} | {a.Source} | {a.Type} | `{val}` |");
            }
            sb.AppendLine();
        }
        File.WriteAllText(Path.Combine(outDir, "classes.md"), sb.ToString());
    }
}
