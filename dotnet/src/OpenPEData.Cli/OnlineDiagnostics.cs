using System.Globalization;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Diagnostics;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Cli;

/// <summary>
/// The diagnostics of "OpenPEData online &lt;host&gt; diag": overview, diagnostic buffer, hardware tree, pending alarms,
/// PROFINET interface, a snapshot as JSON, live following, the text lists of the CPU and a raw dump of the objects
/// the diagnostics read.
/// </summary>
static class OnlineDiagnostics
{
    private static bool Verbose;

    /// <param name="client">The open session.</param>
    /// <param name="host">Address of the CPU, for the output.</param>
    /// <param name="sub">Sub-command.</param>
    /// <param name="rest">Its arguments and switches ("--name value").</param>
    public static async Task<int> RunAsync(S7CommPlusClient client, string host, string sub, string[] rest, CancellationToken ct)
    {
        Verbose = rest.Contains("--verbose");
        int followSeconds = Array.IndexOf(rest, "--seconds") is int si and >= 0 && si + 1 < rest.Length ? int.Parse(rest[si + 1], CultureInfo.InvariantCulture) : 3600;
        switch (sub)
        {
            case "overview": await OverviewAsync(client, host, ct); return 0;
            case "buffer":
            {
                int n = rest.FirstOrDefault(a => !a.StartsWith("--")) is { } s ? (s == "all" ? int.MaxValue : int.Parse(s)) : 30;
                var hw = await client.ReadHardwareTreeAsync(false, ct);
                var (entries, count, chg) = await client.ReadDiagnosticBufferAsync(ct);
                var fmt = await TextsAsync(client, rest.Contains("--de") ? 0x0407u : 0x0409u, ct);
                Console.WriteLine($"Diagnostic buffer: {entries.Count} entries (CPU count {count}, change counter {chg}){(fmt is null ? ", texts: built-in table" : ", texts from the CPU")}");
                foreach (var e in entries.Take(n)) PrintEntry(e, hw, rest.Contains("--raw"), fmt, rest.Contains("--help"));
                return 0;
            }
            case "hw":
            {
                var root = await client.ReadHardwareTreeAsync(true, ct);
                PrintTree(root, "");
                return 0;
            }
            case "alarms":
            {
                int lcid = rest.Contains("--de") ? 0x0407 : 0x0409;
                var alarms = await client.ReadActiveAlarmsAsync(ct);
                Console.WriteLine($"Pending alarms: {alarms.Count}");
                foreach (var a in alarms) PrintAlarm(a, lcid, true);
                return 0;
            }
            case "json":
            {
                int n = rest.FirstOrDefault(a => !a.StartsWith("--")) is { } js ? (js == "all" ? int.MaxValue : int.Parse(js)) : 50;
                await JsonAsync(client, host, n, rest.Contains("--de") ? 0x0407u : 0x0409u, ct);
                return 0;
            }
            case "follow":
            {
                int interval = Array.IndexOf(rest, "--interval") is int ii and >= 0 && ii + 1 < rest.Length ? int.Parse(rest[ii + 1]) : 1000;
                await FollowAsync(client, TimeSpan.FromSeconds(followSeconds), interval, rest.Contains("--de") ? 0x0407u : 0x0409u, ct);
                return 0;
            }
            case "pn":
            {
                PrintPn(await client.ReadPnInterfaceAsync(ct: ct));
                return 0;
            }
            case "texts":
            {
                // diag <host> texts [lcid-hex] [list] [filter]: dump the CPU's text lists
                uint lcid = rest.Length > 0 ? Convert.ToUInt32(rest[0], 16) : 0x0409;
                var lib = await client.ReadTextLibraryAsync(0x8A370000 | lcid, ct);
                // without a language: the first one the CPU holds (English, then German)
                if (lib is null && rest.Length == 0)
                {
                    lcid = 0x0407;
                    lib = await client.ReadTextLibraryAsync(0x8A370000 | lcid, ct);
                }
                if (lib is null) { Console.WriteLine($"the CPU holds no text lists for language 0x{lcid:X4}"); return 1; }
                Console.WriteLine($"language 0x{lcid:X4}");
                int? only = rest.Length > 1 && rest[1] != "x" ? Convert.ToInt32(rest[1], 16) : null;
                string? filter = rest.Length > 2 ? rest[2] : null;
                foreach (var (lid, list) in lib.Lists.OrderBy(k => k.Key))
                {
                    if (only is int o && o != lid) continue;
                    Console.WriteLine($"list 0x{lid:X4}: {list.Count} texts");
                    if (only is null && filter is null) continue;
                    foreach (var (tid, t) in list.OrderBy(k => k.Key))
                        if (filter is null || t.Contains(filter, StringComparison.OrdinalIgnoreCase))
                            Console.WriteLine($"  0x{tid:X4}: {t.Replace("\n", " / ")}");
                }
                return 0;
            }
            case "probe": await ProbeAsync(client, rest, ct); return 0;
            default:
                Console.Error.WriteLine($"error: unknown diag command '{sub}'");
                return 2;
        }
    }

    // ---- output ------------------------------------------------------------------------------------

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
    private static string Ms(long? ns) => ns is long v ? (v / 1e6).ToString("0.000", CultureInfo.InvariantCulture) + " ms" : "?";

    private static async Task OverviewAsync(S7CommPlusClient c, string host, CancellationToken ct)
    {
        var st = await c.ReadCpuStatusAsync(ct);
        var cpu = await c.ReadCpuDiagInfoAsync(ct);
        Console.WriteLine($"CPU {host}: {st.OrderNumber}  FW {st.Firmware}  serial {st.SerialNumber}");
        Console.WriteLine($"  Operating state : {st.OperatingState}");
        Console.WriteLine($"  LEDs            : {string.Join(", ", CpuDiagInfo.LedNames.Where(l => cpu.Leds.TryGetValue(l.id, out var v) && v != 0).Select(l => $"{l.name} {CpuDiagInfo.LedText(cpu.Leds[l.id], l.c1, l.c2)}"))}");
        Console.WriteLine($"  Cycle time      : last {Ms(st.LastCycleNs)}, shortest {Ms(st.ShortestCycleNs)}, longest {Ms(st.LongestCycleNs)} (monitoring {Ms(st.MaxCycleTimeConfiguredNs)})");
        // a CPU that does not report a memory area (total 0) gets no line for it
        foreach (var m in new[] { cpu.LoadMemory, cpu.CodeWork, cpu.DataWork, cpu.Retain }.Where(m => m.Total > 0))
            Console.WriteLine($"  {m.Name,-16}: {m.Used,10:N0} of {m.Total,10:N0} bytes used ({m.Percent:0.0} %), free {m.Free:N0}");

        var root = await c.ReadHardwareTreeAsync(true, ct);
        // report the topmost faulty object only (a failed IO device makes all its submodules faulty too)
        var faulty = root.Descendants().Where(n => n.HasFault && !Ancestors(n).Any(a => a.HasFault)).ToList();
        Console.WriteLine();
        Console.WriteLine(faulty.Count == 0 ? "Modules: no faults" : $"Modules with faults: {faulty.Count}");
        foreach (var n in faulty)
            Console.WriteLine($"  ! {Path(n)}: {n.State!.MaintenanceText}; IO state: {n.State.IoStateText}{(n.Ident is { } id ? $"  [{id.OrderNumber} {id.Firmware}]" : "")}");

        var alarms = await c.ReadActiveAlarmsAsync(ct);
        Console.WriteLine();
        Console.WriteLine($"Pending alarms: {alarms.Count}");
        foreach (var a in alarms) PrintAlarm(a, 0x0409, false);

        var pn = await c.ReadPnInterfaceAsync(ct: ct);
        Console.WriteLine();
        PrintPn(pn);

        var (entries, count, _) = await c.ReadDiagnosticBufferAsync(ct);
        Console.WriteLine();
        Console.WriteLine($"Diagnostic buffer: {count} entries, latest 10 (excluding security events):");
        var fmt = await TextsAsync(c, 0x0409, ct);
        foreach (var e in entries.Where(e => e.EventClass != 0x5F).Take(10)) PrintEntry(e, root, false, fmt, false);
    }

    private static IEnumerable<HwNode> Ancestors(HwNode n)
    {
        for (var p = n.Parent; p is not null; p = p.Parent) yield return p;
    }

    private static string Path(HwNode n)
    {
        var parts = new List<string>();
        for (var p = n; p is not null && p.Parent is not null; p = p.Parent)
            if (parts.Count == 0 || parts[^1] != p.Name) parts.Add(p.Name);
        parts.Reverse();
        return string.Join(" / ", parts.Where(s => s.Length > 0));
    }

    private static HwNode? FindSource(HwNode root, ushort id)
    {
        var all = root.Descendants().ToList();
        return all.FirstOrDefault(n => n.RelId == id) ?? all.LastOrDefault(n => (n.RelId & 0xFFFF) == id && n.State is not null);
    }

    /// <summary>Text formatter from the CPU's text lists (null if the CPU has none for this language).</summary>
    private static async Task<DiagTextFormatter?> TextsAsync(S7CommPlusClient c, uint lcid, CancellationToken ct)
    {
        // requested language first, then English / German (a CPU only holds the project languages)
        foreach (uint l in new[] { lcid, 0x0409u, 0x0407u }.Distinct())
        {
            try { if (await c.ReadTextLibraryAsync(0x8A370000 | l, ct) is { Lists.Count: > 0 } lib) return new DiagTextFormatter(lib); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return null;
    }

    private static void PrintEntry(DiagBufferEntry e, HwNode hw, bool raw, DiagTextFormatter? fmt, bool help)
    {
        const string ind = "                             ";
        string src = FindSource(hw, e.SourceObject) is { } n ? Path(n) : $"object 0x{e.SourceObject:X}";
        string[] text = (fmt?.Format(e) ?? e.Text).Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        Console.WriteLine($"{e.Index,4} {Local(e.TimestampUtc)}  16#{e.EventId:X4}  {(e.Incoming ? "IN " : "OUT")} {e.ClassText,-19} {text.FirstOrDefault()}");
        foreach (var l in text.Skip(1)) Console.WriteLine(ind + l);
        foreach (var d in e.Details())
            if ((fmt is null || d.StartsWith("Client IP")) && !text.Any(t => t.Contains(d, StringComparison.OrdinalIgnoreCase)) && !(d.StartsWith("SessionID") && text.Any(t => t.Contains("SessionID"))))
                Console.WriteLine(ind + d);
        if (e.SourceObject != 0) Console.WriteLine($"{ind}source: {src}");
        if (help && fmt?.Help(e) is { } h)
            foreach (var l in h.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)) Console.WriteLine($"{ind}  > {l}");
        if (raw) Console.WriteLine($"{ind}raw: {Convert.ToHexString(e.Raw)}");
    }

    private static void PrintTree(HwNode n, string ind)
    {
        string state = n.State is { } s
            ? (n.HasFault ? $"FAULT: {s.MaintenanceText}; IO {s.IoStateText}" : "ok") + (s.OperatingState != 0 ? $", mode {DiagBufferEntry.ModeText((byte)s.OperatingState)}" : "")
            : "";
        string ident = n.Ident is { } i && i.OrderNumber.Length > 0 ? $"  [{i.OrderNumber}, {i.SerialNumber}, HW {i.Hardware}, {i.Firmware}]" : "";
        string hwid = n.HardwareId is int h and > 0 ? $" HW-ID {h}" : "";
        Console.WriteLine($"{ind}{n.Name} (0x{n.RelId:X}, class {n.ClassId}{hwid}) {state}{ident}");
        foreach (var c in n.Children) PrintTree(c, ind + "  ");
    }

    private static void PrintAlarm(ActiveAlarm a, int lcid, bool verbose)
    {
        string text = (a.FormattedText(2, lcid) ?? "").Replace("\r", "").Split('\n')[0].Trim();
        string where = (a.FormattedText(2, lcid) ?? "").Replace("\r", "").Split('\n').Skip(1).Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? "";
        Console.WriteLine($"  {(a.ComingUtc is { } t ? Local(t) : "?")}  {text}{(where.Length > 0 ? $"  ({where})" : "")}");
        if (!verbose) return;
        if (a.FormattedText(1, lcid) is { Length: > 0 } info) Console.WriteLine($"      {info}");
        Console.WriteLine($"      alarm id 0x{a.AlarmId:X}, {(a.EventId is ushort ev ? $"event 16#{ev:X4}, " : "")}priority {a.Priority}, languages {string.Join(",", a.Languages.Select(l => "0x" + l.ToString("X4")))}");
        if (Verbose)
        {
            foreach (var v in a.AssociatedValues.Take(a.AssociatedValues.FindLastIndex(x => x.Length > 0) + 1)) Console.WriteLine($"      value: {Convert.ToHexString(v)}");
            foreach (var tx in a.Texts) Console.WriteLine($"      text 0x{tx.Key.lcid:X4}/{tx.Key.no}: {tx.Value.Replace("\n", " / ")}");
        }
    }

    private static void PrintPn(PnInterfaceInfo? pn)
    {
        if (pn is null) { Console.WriteLine("PROFINET interface: not readable"); return; }
        Console.WriteLine($"PROFINET interface: name '{pn.StationName}', MAC {pn.Mac}, IP {pn.Ip} / {pn.Mask}, router {pn.Gateway}");
        foreach (var p in pn.Ports)
            Console.WriteLine($"  {p.Name}: {(p.LinkUp ? "link up" : "disconnected")}, {p.MauText}{(p.Peers.Count > 0 ? ", neighbour " + string.Join("; ", p.Peers) : "")}");
    }

    // ---- JSON --------------------------------------------------------------------------------------

    /// <summary>Complete diagnostic snapshot as JSON (for other tools): CPU, LEDs, memory, modules, alarms, PROFINET, buffer.</summary>
    private static async Task JsonAsync(S7CommPlusClient c, string host, int bufferEntries, uint lcid, CancellationToken ct)
    {
        var st = await c.ReadCpuStatusAsync(ct);
        var cpu = await c.ReadCpuDiagInfoAsync(ct);
        var root = await c.ReadHardwareTreeAsync(true, ct);
        var alarms = await c.ReadActiveAlarmsAsync(ct);
        var pn = await c.ReadPnInterfaceAsync(ct: ct);
        var (entries, count, chg) = await c.ReadDiagnosticBufferAsync(ct);
        var fmt = await TextsAsync(c, lcid, ct);
        object Mem(MemoryArea m) => new { m.Name, m.Total, m.Used, m.Free };
        object? Node(HwNode n) => new
        {
            n.Name, RelId = $"0x{n.RelId:X}", n.ClassId, n.HardwareId, Fault = n.HasFault,
            State = n.State is { } s ? new { s.MaintenanceState, Maintenance = s.MaintenanceText, s.IoState, Io = s.IoStateText, s.ComponentStateDetail, s.OperatingState } : null,
            Ident = n.Ident,
            Children = n.Children.Select(Node).ToList(),
        };
        var doc = new
        {
            Host = host,
            ReadAtUtc = DateTime.UtcNow,
            Cpu = new { st.OrderNumber, st.SerialNumber, st.Firmware, st.OperatingState, st.LastCycleNs, st.ShortestCycleNs, st.LongestCycleNs, st.MaxCycleTimeConfiguredNs },
            Leds = CpuDiagInfo.LedNames.Where(l => cpu.Leds.TryGetValue(l.id, out var v) && v != 0)
                .Select(l => new { l.name, Value = cpu.Leds[l.id], Text = CpuDiagInfo.LedText(cpu.Leds[l.id], l.c1, l.c2) }),
            Memory = new[] { Mem(cpu.LoadMemory), Mem(cpu.CodeWork), Mem(cpu.DataWork), Mem(cpu.Retain) },
            FaultyModules = root.Descendants().Where(n => n.HasFault && !Ancestors(n).Any(a => a.HasFault))
                .Select(n => new { Path = Path(n), n.State!.MaintenanceText, n.State.IoStateText, n.Ident }),
            Alarms = alarms.Select(a => new
            {
                a.ComingUtc, AlarmId = $"0x{a.AlarmId:X}", a.EventId, a.Priority,
                Text = a.FormattedText(2, (int)lcid)?.Replace("\r", "").Trim(), Info = a.FormattedText(1, (int)lcid)?.Trim(),
            }),
            Profinet = pn is null ? null : new
            {
                pn.StationName, pn.Mac, pn.Ip, pn.Mask, pn.Gateway,
                Ports = pn.Ports.Select(p => new { p.Name, p.LinkUp, Mau = p.MauText, p.Peers }),
            },
            DiagnosticBuffer = new
            {
                Count = count, ChangeCounter = chg,
                Entries = entries.Take(bufferEntries).Select(e => new
                {
                    e.Index, e.TimestampUtc, EventId = $"16#{e.EventId:X4}", e.Incoming, Class = e.ClassText,
                    Text = (fmt?.Format(e) ?? e.Text).Replace("\r", ""), Raw = Convert.ToHexString(e.Raw),
                }),
            },
            Hardware = Node(root),
        };
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }

    // ---- live mode ---------------------------------------------------------------------------------

    /// <summary>
    /// Poll the CPU and print what changes: new diagnostic buffer entries (change counter RID 9 attr
    /// 3693), alarms coming/going, operating state and LEDs. One session for the whole run, so no
    /// "session termination" entries are produced while following.
    /// </summary>
    private static async Task FollowAsync(S7CommPlusClient c, TimeSpan duration, int intervalMs, uint lcid, CancellationToken ct)
    {
        var hw = await c.ReadHardwareTreeAsync(false, ct);
        var fmt = await TextsAsync(c, lcid, ct);
        var (entries, _, counter) = await c.ReadDiagnosticBufferAsync(ct);
        byte[]? newest = entries.FirstOrDefault()?.Raw;
        var alarms = (await c.ReadActiveAlarmsAsync(ct)).ToDictionary(AlarmKey);
        string state = await StateLineAsync(c, ct);
        Console.WriteLine($"{Local(DateTime.UtcNow)}  following (interval {intervalMs} ms) – {state}; {alarms.Count} pending alarm(s), buffer counter {counter}");
        foreach (var a in alarms.Values) PrintAlarm(a, (int)lcid, false);
        var missing = new HashSet<string>();
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
        {
            await Task.Delay(intervalMs, ct);
            var cnt = await c.ReadAttributesAsync(DiagIds.DiagBufferRid, new[] { DiagIds.DiagBufferChangeCounter }, ct);
            int now = cnt.TryGetValue(DiagIds.DiagBufferChangeCounter, out var v) && v.Scalar is not null ? Convert.ToInt32(v.Scalar) : counter;
            if (now != counter)
            {
                counter = now;
                (entries, _, _) = await c.ReadDiagnosticBufferAsync(ct);
                var fresh = entries.TakeWhile(e => newest is null || !e.Raw.AsSpan().SequenceEqual(newest)).ToList();
                newest = entries.FirstOrDefault()?.Raw ?? newest;
                foreach (var e in Enumerable.Reverse(fresh)) PrintEntry(e, hw, false, fmt, false);
            }
            // an alarm is "gone" only when it is missing in two polls in a row (single Explores now and then return no objects)
            var current = (await c.ReadActiveAlarmsAsync(ct)).ToDictionary(AlarmKey);
            foreach (var (k, a) in current) if (!alarms.ContainsKey(k)) { Console.Write("+ ALARM"); PrintAlarm(a, (int)lcid, Verbose); }
            foreach (var (k, a) in alarms)
            {
                if (current.ContainsKey(k)) { missing.Remove(k); continue; }
                if (missing.Add(k)) { current[k] = a; continue; }
                missing.Remove(k);
                Console.Write("- GONE "); PrintAlarm(a, (int)lcid, false);
            }
            alarms = current;
            string st = await StateLineAsync(c, ct);
            if (st != state) { Console.WriteLine($"{Local(DateTime.UtcNow)}  {st}"); state = st; }
        }
    }

    private static string AlarmKey(ActiveAlarm a) => $"{a.AlarmId:X}";

    private static async Task<string> StateLineAsync(S7CommPlusClient c, CancellationToken ct)
    {
        var (_, op) = await c.ReadOperatingStateAsync(ct);
        var cpu = await c.ReadCpuDiagInfoAsync(ct);
        return $"{op}; LEDs " + string.Join(", ", CpuDiagInfo.LedNames.Where(l => cpu.Leds.TryGetValue(l.id, out var x) && x != 0)
            .Select(l => $"{l.name} {CpuDiagInfo.LedText(cpu.Leds[l.id], l.c1, l.c2)}"));
    }

    // ---- raw probing -------------------------------------------------------------------------------

    private static async Task ProbeAsync(S7CommPlusClient c, string[] extra, CancellationToken ct)
    {
        if (extra.Length >= 2 && extra[0] == "attrs")
        {
            // diag <host> probe attrs <obj-hex> <attr> [attr …]
            uint obj = Convert.ToUInt32(extra[1], 16);
            var ids = extra.Skip(2).Select(uint.Parse).ToArray();
            foreach (var kv in await c.ReadAttributesAsync(obj, ids, ct))
                Console.WriteLine($"  0x{obj:X}.{kv.Key} = {Describe(kv.Value)}");
            return;
        }
        if (extra.Length >= 2 && extra[0] == "path")
        {
            uint obj = Convert.ToUInt32(extra[1], 16);
            var ids = extra.Skip(2).Select(uint.Parse).ToArray();
            var (rv, v) = await c.GetVarSubStreamedPathAsync(obj, ids, ct);
            Console.WriteLine($"  rv=0x{rv:X} {Describe(v)}");
            return;
        }
        if (extra.Length >= 1 && extra[0] == "explore")
        {
            // diag <host> probe explore <obj-hex> [requestId] [attr …]
            uint obj = Convert.ToUInt32(extra[1], 16);
            uint req = extra.Length > 2 ? uint.Parse(extra[2]) : 0;
            var ids = extra.Skip(3).Select(uint.Parse).ToArray();
            var (rv, objs) = await c.ExploreFilteredAsync(obj, req, ids, true, ct);
            Console.WriteLine($"rv=0x{rv:X}");
            foreach (var o in objs) Dump(o, "");
            return;
        }

        var hw = await c.GetLinkAsync(0x31, 2270, ct);
        Console.WriteLine($"GetLink 0x31/2270: {string.Join(", ", hw.Select(x => "0x" + x.ToString("X")))}");
        uint[] hwAttrs = { 233, 604, 4014, 2259, 2237, 3688, 4634, 4635, 4633 };
        foreach (uint o in hw.Prepend(0x31u))
        {
            Console.WriteLine($"HW object 0x{o:X}:");
            foreach (var kv in await c.ReadAttributesAsync(o, hwAttrs, ct))
                Console.WriteLine($"  {kv.Key} = {Describe(kv.Value)}");
        }
        async Task Attrs(uint obj, params uint[] ids)
        {
            Console.WriteLine($"object 0x{obj:X}:");
            foreach (uint id in ids)
            {
                try
                {
                    foreach (var kv in await c.ReadAttributesAsync(obj, new[] { id }, ct))
                        Console.WriteLine($"  {kv.Key} = {Describe(kv.Value)}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Console.WriteLine($"  {id}: {ex.Message}"); }
            }
        }
        await Attrs(0x32, 233, 3701, 4570, 2416, 2417, 2418, 2419, 4554, 4555, 4556, 4557, 8502, 3451, 7920, 4196);
        await Attrs(0x33, 233, 2116, 2117);
        await Attrs(0x34, 233, 2237, 2171, 2172, 2173, 2174, 2175);
        await Attrs(0x31, 4063, 4064, 4065, 3753);
        await Attrs(0x40, 233, 2371, 3753);
        await Attrs(0x1, 2459);
        await Attrs(0x9, 2446, 2497, 2498, 2499, 3693);
        var (rv8, alarms) = await c.ExploreFilteredAsync(0x8, 2667, Array.Empty<uint>(), true, ct);
        Console.WriteLine($"Explore 0x8 / 2667: rv=0x{rv8:X}, {alarms.Count} objects");
        foreach (var o in alarms) Dump(o, "  ");
    }

    private static void Dump(PObject o, string ind)
    {
        Console.WriteLine($"{ind}obj relId=0x{o.RelationId:X8} class={o.ClassId} flags={o.ClassFlags} aid={o.AttributeId}");
        foreach (var a in o.Attributes) Console.WriteLine($"{ind}  attr {a.Key} = {Describe(a.Value)}");
        foreach (var rl in o.Relations) Console.WriteLine($"{ind}  rel {rl.Key} -> 0x{rl.Value:X8}");
        foreach (var ch in o.Children) Dump(ch, ind + "  ");
    }

    internal static string Describe(PValue v)
    {
        if (v.Items is { } items)
        {
            var parts = items.Select((x, i) => (v.SparseKeys is { } k ? k[i] + ":" : "") + (x is byte[] b ? Convert.ToHexString(b) : x?.ToString()));
            string joined = string.Join(", ", parts);
            return $"{v.Datatype}[{items.Count}] {{{(joined.Length > 6000 ? joined[..6000] + "…" : joined)}}}";
        }
        if (v.Scalar is byte[] blob) return $"Blob[{blob.Length}] {Convert.ToHexString(blob.AsSpan(0, Math.Min(blob.Length, int.TryParse(Environment.GetEnvironmentVariable("DIAG_BLOBMAX"), out var bm) ? bm : 96)))}";
        if (v.Members is { } members)
            return $"Struct(0x{v.StructId:X}){{{string.Join(", ", members.Select(m => $"{m.Key}: {Describe(m.Value)}"))}}}";
        if (v.Scalar is IFormattable f) return $"{v.Datatype}={f.ToString(null, CultureInfo.InvariantCulture)}";
        return $"{v.Datatype}={v.Scalar}";
    }
}
