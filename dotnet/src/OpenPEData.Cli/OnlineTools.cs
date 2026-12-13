using System.Text;
using OpenPEData.Online;
using OpenPEData.Online.Blocks;
using OpenPEData.Online.Monitoring;
using OpenPEData.Online.Protocol;
using OpenPEData.Online.Transport;

namespace OpenPEData.Cli;

/// <summary>Commands of "OpenPEData online" that work on the objects and attributes of the CPU.</summary>
static class OnlineTools
{
    /// <summary>The dictionaries of the connection (--dict), for the tools that decode blocks.</summary>
    public static BlobDecompressor Dictionaries { get; set; } = null!;

    /// <summary>The folder given with --dict; empty when none was given.</summary>
    public static string DictionaryFolder { get; set; } = "";

    /// <summary>The folder with the code points of earlier runs for one CPU, the same the library uses.</summary>
    public static string Cache(string host) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenPEData", "online-cache", string.Join("_", host.Split(Path.GetInvalidFileNameChars())));

    /// <summary>The networks <paramref name="from"/> to <paramref name="to"/> of a program status text.</summary>
    public static string Networks(string text, int from, int to)
    {
        var kept = new StringBuilder();
        bool keep = true;
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("Network ", StringComparison.Ordinal))
            {
                string number = new(line.Skip(8).TakeWhile(char.IsDigit).ToArray());
                keep = int.TryParse(number, out int n) && n >= from && n <= to;
            }
            if (keep) kept.Append(line.TrimEnd('\r')).Append('\n');
        }
        return kept.ToString();
    }

    /// <summary>A value of the CPU as one line.</summary>
    public static string Describe(PValue v)
    {
        if (v.Items is { } items)
        {
            var parts = items.Select((x, i) => (v.SparseKeys is { } k ? k[i] + ":" : "") + (x is byte[] b ? Convert.ToHexString(b) : x?.ToString()));
            string joined = string.Join(", ", parts);
            return $"{v.Datatype}[{items.Count}] {{{(joined.Length > 200 ? joined[..200] + "…" : joined)}}}";
        }
        if (v.Scalar is byte[] blob) return $"Blob[{blob.Length}] {Convert.ToHexString(blob.AsSpan(0, Math.Min(blob.Length, 48)))}";
        if (v.Members is { } members)
        {
            string inner = string.Join(", ", members.Select(m => $"{m.Key}: {Describe(m.Value)}"));
            return $"Struct(0x{v.StructId:X}){{{(inner.Length > 300 ? inner[..300] + "…" : inner)}}}";
        }
        return v.ToString() ?? "";
    }

    static string AttributeName(uint id) => id switch
    {
        233 => "Name",
        2449 => "IdentES",
        2521 => "BlockNumber",
        2544 => "InterfaceDescription",
        2546 => "LineComments",
        2589 => "DebugInfo",
        2548 => "DB.ValueInitial",
        2550 => "DB.ValueActual",
        4288 => "Comment",
        _ => "",
    };

    /// <summary>block --out: every attribute of one block; compressed parts as XML files, the source text as .scl.</summary>
    public static async Task<int> DumpBlockAsync(PlcConnection plc, string type, int number, string folder, Action<string> output,
        Action<string> error, CancellationToken ct)
    {
        var client = plc.Client;
        var decomp = plc.Dictionaries;
        var allBlocks = await client.ListBlocksAsync(ct);
        var blk = allBlocks.FirstOrDefault(b => b.Type == type && b.Number == number);
        if (blk is null)
        {
            error($"error: {type}{number} not found in the CPU");
            return 1;
        }
        var (rv, objs) = await client.ExploreAsync(blk.RelationId, [], false, ct);
        if (objs.Count == 0)
        {
            error($"error: the CPU returned nothing for the block (return value 0x{rv:X})");
            return 1;
        }
        var o = objs[0];
        Directory.CreateDirectory(folder);
        var xmlByAttr = new Dictionary<string, string>();
        output($"{type}{number} \"{blk.Name}\"  relation 0x{o.RelationId:X8}  class {o.ClassId}  {o.Attributes.Count} attributes  (dictionaries: {decomp.DictionaryCount})");
        foreach (var (id, v) in o.Attributes)
        {
            var blobs = new List<(string Suffix, byte[] Data)>();
            if (v.Scalar is byte[] b1) blobs.Add(("", b1));
            else if (v.Datatype == S7Datatype.Blob && v.Items is { } its)
                for (int i = 0; i < its.Count; i++)
                    if (its[i] is byte[] bi) blobs.Add(($"_{(v.SparseKeys is { } k ? k[i] : (uint)i)}", bi));
            if (blobs.Count == 0)
            {
                output($"  {id,5} {AttributeName(id),-24} {Describe(v)}");
                continue;
            }
            foreach (var (suffix, data) in blobs)
            {
                string info = $"Blob[{data.Length}]";
                if (BlobDecompressor.DictId(data) is uint did)
                {
                    string kind = BlobDecompressor.KindOf(did, id);
                    try
                    {
                        byte[] plain = decomp.Decompress(data);
                        xmlByAttr[$"{id}{suffix}"] = Encoding.UTF8.GetString(plain);
                        string file = Path.Combine(folder, $"{id}{suffix}_{kind}.xml");
                        File.WriteAllBytes(file, plain);
                        info += $" {kind} -> {plain.Length} B  {file}";
                    }
                    catch (Exception ex) { info += $" {kind}: {ex.Message}"; }
                }
                else if (data.Length > 0)
                {
                    File.WriteAllBytes(Path.Combine(folder, $"{id}{suffix}.bin"), data);
                    info += $" raw {Convert.ToHexString(data.AsSpan(0, Math.Min(16, data.Length)))}…";
                }
                output($"  {id,5}{suffix} {AttributeName(id),-24} {info}");
            }
        }
        string? Xml(string key) => xmlByAttr.TryGetValue(key, out var x) ? x : null;
        var bodies = xmlByAttr.Where(kv => kv.Key.StartsWith("2533_", StringComparison.Ordinal) && kv.Value.Contains("<Network"))
            .OrderBy(kv => uint.Parse(kv.Key[5..])).Select(kv => kv.Value);
        string comments = string.Join("", xmlByAttr.Where(kv => kv.Key.StartsWith("2546", StringComparison.Ordinal)).Select(kv => kv.Value));
        var typeNames = allBlocks.Where(b => b.IsProgramBlock).ToDictionary(b => b.RelationId, b => b.Name);
        try
        {
            string scl = SclRenderer.RenderBlock(type, number, blk.Name, Xml("2544"),
                comments.Length > 0 ? (xmlByAttr.Count(kv => kv.Key.StartsWith("2546", StringComparison.Ordinal)) == 1 ? comments : Xml("2546_1")) : null,
                bodies, rid => typeNames.TryGetValue(rid, out var n) ? n : null,
                xmlByAttr.Where(kv => kv.Key.StartsWith("2583", StringComparison.Ordinal)).Select(kv => kv.Value).FirstOrDefault(),
                string.Concat(xmlByAttr.Where(kv => kv.Key.StartsWith("2585", StringComparison.Ordinal)).Select(kv => kv.Value)));
            string sclFile = Path.Combine(folder, $"{type}{number}.scl");
            File.WriteAllText(sclFile, scl);
            output($"Source: {sclFile}");
        }
        catch (Exception ex)
        {
            error("note: no source text: " + ex.Message);
        }
        return 0;
    }
    public static readonly string[] RawCommands = ["cotp", "tls", "session", "legacyprobe", "legacysession"];
    public static readonly string[] SessionCommands = ["limits", "probe", "explore", "attrscan"];

    /// <summary>Connection tests: every command opens the connection it tests itself.</summary>
    public static async Task<int> RawAsync(string command, string host, int port, string? password, Action<string> output, CancellationToken ct)
    {
        switch (command)
        {
            case "cotp":
            {
                using var cotp = new TpktCotpClient();
                await cotp.ConnectAsync(host, port, ct: ct);
                output($"COTP connected to {host}:{port}, negotiated TPDU size = {cotp.TpduSize} bytes");
                return 0;
            }
            case "tls":
            {
                using var client = new S7CommPlusClient();
                await client.ConnectAsync(host, port, ct);
                output(client.IsSecure ? $"TLS 1.3 established to {host}" : $"connected to {host} without TLS: the CPU does not offer it");
                return 0;
            }
            case "session":
            {
                using var client = new S7CommPlusClient();
                await client.ConnectAsync(host, port, ct);
                await client.CreateSessionAsync(ct);
                output($"Session created: SessionId=0x{client.SessionId:X8} SessionId2=0x{client.SessionId2:X8}");
                if (client.ServerSessionObject is { } so)
                    output($"  server session object: class=0x{so.ClassId:X} attributes={so.Attributes.Count} relations={so.Relations.Count}");
                if (client.ServerSessionVersion is { } version)
                    output($"  server session version: {version}  identification \"{client.SessionPaomString}\"");
                return 0;
            }
            case "legacyprobe":
            {
                // a CPU without TLS: the answer to CreateObject over plain COTP, with fingerprint, challenge and identification
                using var client = new S7CommPlusClient();
                byte[] resp = await client.ProbeLegacyCreateObjectAsync(host, ct: ct);
                output($"CreateObject response ({resp.Length} bytes):");
                output(Convert.ToHexString(resp));
                static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'F' or >= (byte)'a' and <= (byte)'f';
                for (int i = 0; i + 3 < resp.Length; i++)
                    if (resp[i + 2] == (byte)':' && IsHex(resp[i]) && IsHex(resp[i + 1]))
                    {
                        int end = i + 3;
                        while (end < resp.Length && IsHex(resp[end])) end++;
                        if (end - i >= 10)
                        {
                            string fp = Encoding.ASCII.GetString(resp, i, end - i);
                            output($"  fingerprint @0x{i:X}: \"{fp}\"  (family {fp[..2]})");
                        }
                    }
                for (int i = 0; i + 6 < resp.Length; i++)
                    if (resp[i] == 0xA3 && resp[i + 1] == 0x82 && resp[i + 2] == 0x2F)
                    {
                        int len = resp[i + 5], off = i + 6;
                        if (off + len <= resp.Length) output($"  challenge ({len} bytes) @0x{off:X}: {Convert.ToHexString(resp, off, len)}");
                    }
                for (int i = 0; i + 6 < resp.Length; i++)
                    if (resp[i] == 0xA3 && resp[i + 1] == 0x82 && resp[i + 2] == 0x3F && resp[i + 3] == 0x00 && resp[i + 4] == 0x15)
                    {
                        int len = resp[i + 5];
                        if (i + 6 + len <= resp.Length) output($"  identification: \"{Encoding.ASCII.GetString(resp, i + 6, len)}\"");
                    }
                return 0;
            }
            default:
            {
                // a CPU without TLS: session with challenge authentication, optional login with --password
                using var client = new S7CommPlusClient();
                await client.ConnectLegacyAsync(host, ct: ct);
                output($"Session without TLS established. SessionId=0x{client.SessionId:X8} fingerprint={client.LegacyFingerprint}");
                await client.SessionSetupAsync(ct);
                var (_, level) = await client.GetVarSubStreamedAsync(client.SessionId, 1842, ct);
                var st = await client.ReadCpuStatusAsync(ct);
                output($"  operating state : {st.OperatingState} (raw {st.OperatingStateRaw})");
                output($"  protection level: {level}");
                output($"  order number    : {st.OrderNumber}");
                output($"  serial number   : {st.SerialNumber}");
                output($"  firmware        : {st.Firmware} (hardware version {st.HardwareVersion})");
                if (!string.IsNullOrEmpty(password))
                {
                    var lr = await client.LegitimateLegacyAsync(password, ct);
                    output($"  login           : protection {lr.BeforeLevel} -> {lr.AfterLevel} (return value 0x{lr.SetReturnValue:X}) => {(lr.Succeeded ? "accepted" : "rejected")}");
                }
                await client.CloseSessionAsync(ct);
                return 0;
            }
        }
    }

    /// <summary>Raw access to objects and attributes over the open session. Reads only.</summary>
    public static async Task<int> SessionAsync(string command, PlcConnection plc, string[] args, Action<string> output, CancellationToken ct)
    {
        var client = plc.Client;
        switch (command)
        {
            case "limits":
            {
                var limits = await client.ReadSystemLimitsAsync(ct);
                output($"System limits ({limits.Count} items):");
                string[] names = ["", "maxTagsPerRead", "maxTagsPerWrite", "maxSubscriptions", "maxAttributes", "subscriptionMemory"];
                foreach (var kv in limits)
                    output($"  item {kv.Key} ({(kv.Key < names.Length ? names[kv.Key] : "?")}): {kv.Value}");
                return 0;
            }
            case "probe":
            {
                (uint Obj, ushort Attr, string Name)[] probes =
                [
                    (52, 2167, "CPUexecUnit.operatingStateReq"),
                    (52, 2671, "CPUexecUnit.DAI_AllStatesInfo"),
                    (52, 3474, "CPUexecUnit.AS_CGS_AllStatesInfo"),
                    (client.SessionId, 2167, "Session.operatingStateReq"),
                    (client.SessionId, 1842, "Session.EffectiveProtectionLevel"),
                ];
                foreach (var (obj, attr, name) in probes)
                {
                    try
                    {
                        var (rv, pv) = await client.GetVarSubStreamedAsync(obj, attr, ct);
                        output($"  obj={obj} attr={attr} ({name}): returnValue=0x{rv:X} value={pv}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        output($"  obj={obj} attr={attr} ({name}): {ex.Message}");
                    }
                }
                return 0;
            }
            case "explore":
            {
                // explore <relation id hex> [attribute ids...] [--rec]
                if (args.Length == 0) throw new ArgumentException("explore needs the relation id of an object (hex)");
                uint rid = Convert.ToUInt32(args[0], 16);
                bool recursive = args.Contains("--rec");
                var attrs = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).Select(uint.Parse).ToArray();
                var (rv, objs) = await client.ExploreAsync(rid, attrs, recursive, ct);
                output($"returnValue=0x{rv:X}, {objs.Count} objects");
                void Dump(PObject o, string ind)
                {
                    output($"{ind}obj relId=0x{o.RelationId:X8} class={o.ClassId} flags={o.ClassFlags} aid={o.AttributeId}");
                    foreach (var a in o.Attributes) output($"{ind}  attr {a.Key} = {Describe(a.Value)}");
                    foreach (var rl in o.Relations) output($"{ind}  rel {rl.Key} -> 0x{rl.Value:X8}");
                    if (o.VarTypes is { } vts)
                        for (int i = 0; i < vts.Count; i++)
                        {
                            var e = vts[i];
                            string nm = o.VarNames is { } vn && i < vn.Count ? vn[i] : "?";
                            output($"{ind}  var {nm,-24} lid={e.Lid} sdt={e.Softdatatype} oit={e.OffsetInfoType} flags=0x{e.AttributeFlags:X4} bit=0x{e.BitOffsetInfo:X2} opt={e.Offset.OptAddress} nonopt={e.Offset.NonOptAddress}");
                        }
                    foreach (var c in o.Children) Dump(c, ind + "  ");
                }
                foreach (var o in objs) Dump(o, "");
                return 0;
            }
            default:
            {
                // attrscan <relation id hex> <from> <to>: reads the attributes of one object one by one
                if (args.Length < 3) throw new ArgumentException("attrscan needs <relation id hex> <from> <to>");
                uint rid = Convert.ToUInt32(args[0], 16);
                ushort from = ushort.Parse(args[1]), to = ushort.Parse(args[2]);
                int served = 0;
                for (int a = from; a <= to; a++)
                {
                    try
                    {
                        var (rv, pv) = await client.GetVarSubStreamedAsync(rid, (ushort)a, ct);
                        if (unchecked((long)rv) < 0) continue;
                        served++;
                        output($"  {a}: {Describe(pv)}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        output($"  {a}: {ex.GetType().Name} {ex.Message}");
                        break;
                    }
                }
                output($"object 0x{rid:X}: {served} of the attributes {from} to {to} served");
                return 0;
            }
        }
    }
    /// <summary>
    /// cpverify &lt;folder&gt; [BLOCK ...] [--points] [--all] [--gaps] [--unlock class,class]: offline, compares the code point
    /// model of every block folder (XML parts, DebugInfo.xml, codepoints.txt) with the debug information of the compiler.
    /// </summary>
    public static int VerifyCodePoints(string[] args, Action<string> output)
    {
        if (args.Contains("--print-unlocked"))
        {
            output(string.Join(",", PositionCoverage.Unlocked.OrderBy(k => k)));
            return 0;
        }
        if (args.Length == 0) throw new ArgumentException("cpverify needs a folder");
        bool points = args.Contains("--points");
        int ui = Array.IndexOf(args, "--unlock");
        var want = args.Skip(1).Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && i + 1 != ui + 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int bad = 0, total = 0, coveredTotal = 0, coveredBad = 0;
        IReadOnlySet<string> unlock = ui >= 0 && ui + 1 < args.Length
            ? new HashSet<string>(args[ui + 1].Split(','), StringComparer.Ordinal)
            : PositionCoverage.Unlocked;
        foreach (var dir in Directory.GetDirectories(args[0]).OrderBy(d => d.Length).ThenBy(d => d))
        {
            string blk = Path.GetFileName(dir);
            if (want.Count > 0 && !want.Contains(blk)) continue;
            string type = blk[..2];
            string diText = File.Exists(Path.Combine(dir, "DebugInfo.xml")) ? File.ReadAllText(Path.Combine(dir, "DebugInfo.xml")) : "";
            if (!diText.Contains("<DebugInfo"))
            {
                output($"{blk,-5} skipped: no decoded debug information");
                continue;
            }
            var src = Online.Monitoring.BlockSource.FromDirectory(dir, type, int.Parse(blk[2..]));
            var cps = File.ReadAllText(Path.Combine(dir, "codepoints.txt")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => Convert.ToUInt32(c, 16)).ToList();
            var mon = BlockMonitor.Create(src, cps);
            var reference = CodePointReference.Parse(diText);
            var dev = reference.Compare(mon);
            total++;
            int errors = dev.Count(d => d.IsPositionError);
            if (errors > 0 || !mon.MappingExact) bad++;
            var gaps = PositionCoverage.Uncovered(src, unlock);
            var gate = MonitorSafety.CheckVocabulary(src, mon, unlock);
            if (gate.Verified)
            {
                coveredTotal++;
                if (errors > 0 || !mon.MappingExact) coveredBad++;
            }
            output($"{blk,-5} {mon.MappingInfo}: {mon.MeasuringPoints.Count} measuring points, " +
                   $"{(errors == 0 ? "positions as the compiler" : errors + " POSITION ERRORS")}, {dev.Count - errors} content differences, " +
                   (gate.Verified ? "accepted" : gaps.Count > 0 ? $"not covered ({gaps.Count} gaps, first: {gaps[0]})" : "covered but refused: " + gate.Reason));
            if (args.Contains("--gaps")) foreach (var g in gaps) output("    gap " + g);
            foreach (var d in dev.Where(d => d.IsPositionError || args.Contains("--all"))) output("    " + d);
            if (points) output(reference.Describe(mon).TrimEnd());
        }
        output($"{total - bad}/{total} blocks exact");
        output($"{coveredTotal}/{total} blocks accepted, {coveredTotal - coveredBad}/{coveredTotal} of them exact");
        return bad == 0 ? 0 : 1;
    }
}
