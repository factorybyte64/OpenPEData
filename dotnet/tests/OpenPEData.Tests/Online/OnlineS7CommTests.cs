using OpenPEData.Blocks.Mc7;
using OpenPEData.Online;
using OpenPEData.Online.S7Comm;
using OpenPEData.Online.S7Comm.Protocol;
using OpenPEData.Online.S7Comm.Transport;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Tests.Online;

/// <summary>Answers requests from recorded PDUs: the request without its PDU reference selects the answer; requests that
/// were sent more than once (upload parts) take their answers in the recorded order. A further answer line after an
/// answer is a push of a running job (block status) or a job of the CPU (download); <see cref="ReceiveAsync"/> returns
/// them in the recorded order. A request line of type AckData is the answer of the client to a job of the CPU;
/// <see cref="SendAsync"/> checks them in the recorded order.</summary>
sealed class ReplayChannel : IS7Channel
{
    readonly Dictionary<string, Queue<byte[]>> answers = [];
    readonly Queue<byte[]> pushes = new();
    readonly Queue<byte[]> sends = new();

    public ReplayChannel(string fixture)
    {
        string? request = null;
        foreach (var line in File.ReadLines(fixture))
        {
            if (line.StartsWith("> ", StringComparison.Ordinal) && Convert.FromHexString(line[2..]) is { } sent && sent[1] == 0x03)
            {
                // the answer of the client to a job of the CPU (download)
                sends.Enqueue(sent);
                request = null;
            }
            else if (line.StartsWith("> ", StringComparison.Ordinal))
                request = Key(Convert.FromHexString(line[2..]));
            else if (line.StartsWith("< ", StringComparison.Ordinal) && request is not null)
            {
                if (!answers.TryGetValue(request, out var q)) answers[request] = q = new Queue<byte[]>();
                q.Enqueue(Convert.FromHexString(line[2..]));
                request = null;
            }
            else if (line.StartsWith("< ", StringComparison.Ordinal))
                pushes.Enqueue(Convert.FromHexString(line[2..]));
        }
    }

    public Task<byte[]> ReceiveAsync(CancellationToken ct) =>
        pushes.TryDequeue(out var p) ? Task.FromResult(p) : throw new IOException("no recorded push left");

    static string Key(byte[] pdu)
    {
        var b = (byte[])pdu.Clone();
        b[4] = b[5] = 0;
        return Convert.ToHexString(b);
    }

    public Task<byte[]> ExchangeAsync(byte[] pdu, CancellationToken ct)
    {
        if (!answers.TryGetValue(Key(pdu), out var q) || q.Count == 0)
            throw new IOException("no recorded answer for " + Convert.ToHexString(pdu));
        var a = (byte[])(q.Count > 1 ? q.Dequeue() : q.Peek()).Clone();
        a[4] = pdu[4];
        a[5] = pdu[5];
        return Task.FromResult(a);
    }

    public Task SendAsync(byte[] pdu, CancellationToken ct)
    {
        if (!sends.TryDequeue(out var expected) || !pdu.AsSpan().SequenceEqual(expected))
            throw new IOException("unexpected answer to a job of the CPU: " + Convert.ToHexString(pdu));
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}

/// <summary>S7comm (S7-300/400): connection, status, blocks, upload, values and diagnostic buffer against PDUs recorded from
/// S7-PLCSIM V5.4 with the test program of samples/step7/stl300, and the codecs without a CPU.</summary>
public static class OnlineS7CommTests
{
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", "S7Comm", "plcsim300.txt");

    static S7CommConnection Connect() =>
        S7CommConnection.ConnectAsync(new ReplayChannel(Fixture), "plcsim", 0, 2).GetAwaiter().GetResult();

    [Test]
    public static void Status()
    {
        var c = new Check("S7comm status (PLCSIM in RUN)");
        using var plc = Connect();
        c.Eq(480, plc.PduLength, "PDU length");
        c.Eq(S7CommFamily.Other, plc.Family, "family of PLCSIM (order number 6ES7 841)");
        c.True(plc.Capabilities.HasFlag(S7CommCapabilities.Upload | S7CommCapabilities.Diagnostics), "capabilities");
        var s = plc.GetStatusAsync().GetAwaiter().GetResult();
        c.Eq("RUN", s.OperatingState, "state");
        c.Eq("RUN-P", s.ModeSelector, "mode selector");
        c.Eq(1, s.ProtectionLevel, "protection level");
        c.Eq("6ES7 841-0CC05-0YA5", s.OrderNumber, "order number");
        c.Eq("V5.4.8", s.Firmware, "firmware");
        c.Eq(S7CommFamily.Other, s.Family, "family");
        c.True(s.CycleTimeMs is > 0 && s.MinCycleTimeMs <= s.CycleTimeMs && s.CycleTimeMs <= s.MaxCycleTimeMs, "cycle times");
        c.Eq(true, s.Leds.FirstOrDefault(l => l.Name == "RUN")?.On, "RUN LED");
        c.Eq(false, s.Leds.FirstOrDefault(l => l.Name == "STOP")?.On, "STOP LED");
        c.True(s.Memory.Any(m => m.Name == "Work memory" && m.Used > 0), "work memory");
        c.True(s.Clock is { Year: 2026 }, "clock");
        c.Eq(0, s.Problems.Count, "problems: " + string.Join("; ", s.Problems));
        c.Done();
    }

    [Test]
    public static void Blocks()
    {
        var c = new Check("S7comm block list and block information");
        using var plc = Connect();
        var blocks = plc.GetBlocksAsync().GetAwaiter().GetResult();
        c.Eq(28, blocks.Count, "blocks without system blocks");
        c.Eq("OB1", blocks[0].Type + blocks[0].Number, "first block");
        string Lang(string t, int n) => blocks.FirstOrDefault(b => b.Type == t && b.Number == n)?.Language ?? "?";
        c.Eq("STL", Lang("FC", 100), "FC100");
        c.Eq("LAD", Lang("FC", 2), "FC2");
        c.Eq("FBD", Lang("FC", 3), "FC3");
        c.Eq("SCL", Lang("FC", 20), "FC20");
        c.Eq("GRAPH", Lang("FB", 10), "FB10");
        c.Eq("DB", Lang("DB", 1), "DB1");
        c.Eq("SDB", Lang("SDB", 1), "SDB1");
        var all = plc.GetBlocksAsync(true).GetAwaiter().GetResult();
        // PLCSIM counts 80 SFCs but lists 67 (the list is complete: last data unit)
        c.Eq(67, all.Count(b => b.Type == "SFC"), "SFCs");
        c.Eq(26, all.Count(b => b.Type == "SFB"), "SFBs");

        var i = plc.GetBlockInfoAsync("FC", 100).GetAwaiter().GetResult();
        c.Eq(1166, i.LoadLength, "load length");
        c.Eq(682, i.Mc7Length, "MC7 length");
        c.Eq(302, i.LocalDataLength, "local data");
        c.Eq(0x6474, i.Checksum, "checksum");
        c.Eq("0.1", i.Version, "version");
        c.Eq(false, i.IsKnowHowProtected, "know-how protection");
        c.Eq(new DateTime(2026, 12, 20, 10, 21, 52, 931), i.CodeTimestamp, "code time stamp");
        var db = plc.GetBlockInfoAsync("DB", 1).GetAwaiter().GetResult();
        c.Eq("DB", db.Language, "DB1 language");
        c.Eq(194, db.LoadLength, "DB1 load length");
        H.Throws<PlcConnectionException>(c, () => plc.GetBlockInfoAsync("FC", 999).GetAwaiter().GetResult(), "FC999 does not exist");
        c.Done();
    }

    [Test]
    public static void Upload()
    {
        var c = new Check("S7comm upload = offline project (stl300)");
        using var plc = Connect();
        var fc = plc.ReadBlockAsync("FC", 100).GetAwaiter().GetResult();
        c.Eq(1166, fc.Bytes.Length, "bytes");
        c.Eq(fc.LoadLength, fc.Bytes.Length, "load length = bytes");
        c.Eq("FC100", fc.ToString(), "name");
        c.Eq(682, fc.Code.Length, "code");
        c.Eq(200, fc.NetworkLengths.Count, "networks");
        // the networks are followed by the block end (BE, 65 00)
        c.Eq(fc.Code.Length - 2, fc.NetworkLengths.Sum(), "network lengths = code without BE");
        c.Eq("6500", Convert.ToHexString(fc.Code[^2..]), "BE");
        var statements = fc.Decode();
        c.Eq("A I 0.0", statements[0].ToString(), "first statement");
        c.True(statements.All(s => s.IsKnown), "all statements known");

        using var project = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var offline = project.GetContent().Programs.SelectMany(p => p.Blocks).First(b => b.Type == "FC" && b.Number == 100);
        c.Eq(Convert.ToHexString(offline.Code.Span), Convert.ToHexString(fc.Code), "code = offline compiled code");

        var db = plc.ReadBlockAsync("DB", 1).GetAwaiter().GetResult();
        c.Eq("DB", db.Language, "DB1 language");
        c.Eq(0, db.Decode().Count, "no statements for a DB");
        var graph = plc.ReadBlockAsync("FB", 10).GetAwaiter().GetResult();
        c.Eq("GRAPH", graph.Language, "FB10 language");
        c.True(graph.Bytes.Length > 1000, "FB10 needs several upload parts");
        c.Eq(graph.LoadLength, graph.Bytes.Length, "FB10 length");
        // PLCSIM uploads system functions too
        c.Eq("SFC", plc.ReadBlockAsync("SFC", 0).GetAwaiter().GetResult().Type, "SFC0");
        c.Done();
    }

    /// <summary>Protection level 3 with a password (recorded in this order: wrong password, upload without password,
    /// upload with the right password).</summary>
    [Test]
    public static void Password()
    {
        var c = new Check("S7comm password (PLCSIM, protection level 3)");
        var channel = new ReplayChannel(Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", "S7Comm", "plcsim300-protected.txt"));
        S7CommConnection Open() => S7CommConnection.ConnectAsync(channel, "plcsim", 0, 2, identify: false).GetAwaiter().GetResult();

        using (var plc = Open())
        {
            var e = Assert.Throws<PlcAccessDeniedException>(() => plc.SendPasswordAsync("Wrong123", default).GetAwaiter().GetResult(), "wrong password");
            c.True(e.Message.Contains("wrong password"), "wrong password named: " + e.Message);
        }
        using (var plc = Open())
        {
            var e = Assert.Throws<PlcAccessDeniedException>(() => plc.ReadBlockAsync("FC", 100).GetAwaiter().GetResult(), "upload without password");
            c.True(e.Message.Contains("password required"), "password required named: " + e.Message);
        }
        using (var plc = Open())
        {
            plc.SendPasswordAsync("Pw7Test9", default).GetAwaiter().GetResult();
            var b = plc.ReadBlockAsync("FC", 100).GetAwaiter().GetResult();
            c.Eq("FC", b.Type, "type");
            c.Eq(100, b.Number, "number");
            c.Eq(1166, b.LoadLength, "load length");
            c.Eq("A I 0.0", b.Decode()[0].ToString(), "first statement");
        }
        c.Done();
    }

    static readonly string[] ValueAddresses = ["MW0", "M1.0", "DB1.DBW0", "DB1.DBD2:REAL", "IW0:INT", "T5", "C3", "DB1.DBB0:STRING[10]",
        "DB99.DBW0", "DB2.DBB0", "DB1.DBB0:STRING[254]"];

    [Test]
    public static void Capabilities()
    {
        var c = new Check("S7comm capabilities by family");
        using var plc = Connect();
        plc.Family = S7CommFamily.S7_1500;
        c.Eq(S7CommCapabilities.Values, plc.Capabilities, "S7-1500 over PUT/GET: values only");
        Assert.Throws<PlcOperationNotSupportedException>(() => plc.GetBlocksAsync().GetAwaiter().GetResult(), "block list on an S7-1500");
        Assert.Throws<PlcOperationNotSupportedException>(() => plc.GetDiagnosticsAsync().GetAwaiter().GetResult(), "diagnostic buffer on an S7-1500");
        c.Eq("16#0000", plc.ReadValuesAsync(ValueAddresses).GetAwaiter().GetResult()[0].Value, "values stay readable");
        c.Eq(S7CommFamily.S7_400, S7CommTexts.Family("6ES7 416-3XR05-0AB0"), "S7-400");
        c.Eq(S7CommFamily.Et200Cpu, S7CommTexts.Family("6ES7 151-8AB01-0AB0"), "ET 200S CPU");
        c.Eq(S7CommFamily.WinAc, S7CommTexts.Family("6ES7 671-0LE08-0YA0"), "WinAC RTX");
        c.Done();
    }

    [Test]
    public static void CompareOnlineOffline()
    {
        var c = new Check("S7comm online/offline comparison");
        var fc200 = Mc7BlockStamp.Of(Mc7Block.Parse(Convert.FromHexString(ProtectedFc200)));
        c.Eq(6, fc200.Mc7Length, "stamp: code length");
        c.Eq(0xC26D, fc200.Checksum, "stamp: checksum");
        var t = new DateTime(2026, 12, 20, 15, 1, 51, 538);
        var online = new[]
        {
            new Mc7BlockStamp("OB", 1, t, t, 132, 0x3F32), new Mc7BlockStamp("FC", 1, t, t, 10, 1),
            new Mc7BlockStamp("FC", 2, t, t, 10, 1), new Mc7BlockStamp("DB", 1, t, t, 6, 0),
        };
        var offline = new[]
        {
            new Mc7BlockStamp("FC", 2, t.AddSeconds(5), t, 12, 2), new Mc7BlockStamp("FC", 1, t, t, 10, 1),
            new Mc7BlockStamp("OB", 1, t, t, 132, 0), new Mc7BlockStamp("FB", 7, t, t, 40, 9),
        };
        var r = Mc7Compare.Compare(online, offline);
        c.Eq("OB1 FB7 FC1 FC2 DB1", string.Join(" ", r.Select(x => x.ToString())), "order OB, FB, FC, DB");
        c.Eq(Mc7CompareState.Same, r[0].State, "unknown checksum offline does not count");
        c.Eq(Mc7CompareState.OfflineOnly, r[1].State, "only offline");
        c.Eq(Mc7CompareState.Same, r[2].State, "same");
        c.Eq("code time stamp, length, checksum", string.Join(", ", r[3].Differences), "differences");
        c.Eq(Mc7CompareState.OnlineOnly, r[4].State, "only online");
        var diff = Mc7Compare.DiffLines(["A I 0.0", "= Q 0.0", "BE"], ["A I 0.0", "AN I 0.1", "= Q 0.0", "BE"]);
        c.Eq(" A I 0.0|+AN I 0.1| = Q 0.0| BE", string.Join("|", diff.Select(d => d.Kind + d.Text)), "line diff");
        using var plc = Connect();
        var info = plc.GetBlockInfoAsync("FC", 100).GetAwaiter().GetResult();
        c.Eq(info.Mc7Length, info.ToStamp().Mc7Length, "online stamp from the head data");

        // the CPU against the project it was loaded from
        using var project = OpenPEData.Projects.Step7.Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var program = project.GetContent().Programs[0];
        var all = Mc7Compare.Compare(plc.GetBlockStampsAsync().GetAwaiter().GetResult(), program.Blocks.Where(b => b.Type is "OB" or "FB" or "FC" or "DB").Select(b => b.ToStamp()));
        c.Eq(26, all.Count(x => x.State == Mc7CompareState.Same), "PLCSIM: blocks the same as in the project");
        c.Eq("SDB1 SDB2", string.Join(" ", all.Where(x => x.State == Mc7CompareState.OnlineOnly).Select(x => x.ToString())), "PLCSIM: only online");
        c.Eq("", string.Join(" ", all.Where(x => x.State is Mc7CompareState.Different or Mc7CompareState.OfflineOnly).Select(x => x + ":" + x.State + ":" + string.Join("/", x.Differences))), "PLCSIM: no differences");

        // current data of a data block along the declaration of the project
        var data = plc.ReadDataBlockAsync(1).GetAwaiter().GetResult();
        c.Eq(50, data.Length, "DB1: length from the head data");
        var values = program.Blocks.Single(b => b.Type == "DB" && b.Number == 1).ValuesOf(data);
        c.Eq("Limit=500 Enable=TRUE Level=2.500000e+001", string.Join(" ", values.Where(v => v.Name is "Limit" or "Enable" or "Level").Select(v => v.Name + "=" + v.ActualValue)), "DB1: values");
        c.Done();
    }

    [Test]
    public static void OnlineBlockWithOfflineNames()
    {
        var c = new Check("S7comm online block with the names of the project");
        using var plc = Connect();
        using var project = OpenPEData.Projects.Step7.Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var blocks = project.GetContent().Programs[0].Blocks;
        var read = new Dictionary<string, Mc7Block>();
        foreach (var (type, number) in new[] { ("FC", 100), ("FB", 10) })
        {
            var offline = blocks.Single(b => b.Type == type && b.Number == number);
            var online = read[type] = plc.ReadBlockAsync(type, number).GetAwaiter().GetResult();
            var merged = offline.WithOnlineCode(online);
            c.Eq(offline.ToText(), merged.ToText(), $"{type}{number}: same text as offline");
            c.Eq(offline.Networks.Count, merged.Networks.Count, $"{type}{number}: networks");
            c.Eq(online.CodeTimestamp, merged.Modified, $"{type}{number}: head data from the CPU");
            var bare = OpenPEData.Projects.Step7.Step7Block.FromMc7(online);
            c.Eq(offline.Networks.Count, bare.Networks.Count, $"{type}{number}: networks without the project");
            c.True(bare.Networks.Sum(n => n.Lines.Count) > 0, $"{type}{number}: statements without the project");
        }
        c.Eq(1, blocks.Single(b => b.Name == "FB10").WithOnlineCode(read["FB"]).Sequence is null ? 0 : 1, "GRAPH sequence from the online code");
        Assert.Throws<ArgumentException>(() => blocks.Single(b => b.Type == "FC" && b.Number == 100).WithOnlineCode(read["FB"]), "another block");
        c.Done();
    }

    [Test]
    public static void WatchValues()
    {
        var c = new Check("S7comm watch values");
        using var plc = Connect();
        using var stop = new CancellationTokenSource();
        var e = plc.WatchValuesAsync(ValueAddresses, TimeSpan.FromMilliseconds(10), stop.Token).GetAsyncEnumerator(stop.Token);
        c.True(e.MoveNextAsync().AsTask().GetAwaiter().GetResult(), "first reading");
        c.Eq(ValueAddresses.Length, e.Current.Count, "all addresses");
        c.Eq("16#0000", e.Current[0].Value, "MW0");
        stop.Cancel();
        e.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.Throws<ArgumentOutOfRangeException>(() => plc.WatchValuesAsync(ValueAddresses, TimeSpan.Zero).GetAsyncEnumerator().MoveNextAsync().AsTask().GetAwaiter().GetResult(), "interval 0");
        c.Done();
    }

    [Test]
    public static void ProgramStatus()
    {
        var c = new Check("S7comm program status of a block");
        using var plc = Connect();
        using var stop = new CancellationTokenSource();
        var e = plc.MonitorBlockAsync("FC", 1, interval: TimeSpan.Zero, cancellationToken: stop.Token).GetAsyncEnumerator(stop.Token);
        for (int cycle = 1; cycle <= 3; cycle++)
        {
            c.True(e.MoveNextAsync().AsTask().GetAwaiter().GetResult(), "cycle " + cycle);
            var s = e.Current;
            c.Eq("FC", s.Type, "type");
            c.Eq(1, s.Number, "number");
            c.Eq(0, s.Before?.Address ?? -1, "state before the block");
            // FC 1 runs to BEU at 16#2E: 14 statements; L #PAR1 (Raw 0) after L #PAR2 (Factor 2) of the cycle before.
            c.Eq(14, s.Lines.Count, "statements that ran");
            c.Eq("0000 RLO 1 STA 1", s.Lines[0].ToString()[..16], "L #PAR1");
            c.True(s.Lines[0].ToString().EndsWith(" ACCU1 16#00000000 ACCU2 16#00000002", StringComparison.Ordinal), "L #PAR1: accumulators");
            c.Eq(0x7FFFu, s.Lines.Single(l => l.Address == 0x16).Accumulator1 ?? 0, "L L#32767");
            c.True(!s.Lines.Single(l => l.Address == 0x1C).Rlo, ">D is false");
            c.Eq(0x2E, s.Lines[^1].Address, "BEU is the last statement that ran");
            c.True(s.Lines[0].AddressRegister1 is null, "AR1 not asked for");
        }
        stop.Cancel();
        e.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.Throws<ArgumentException>(() => plc.MonitorBlockAsync("DB", 1).GetAsyncEnumerator().MoveNextAsync().AsTask().GetAwaiter().GetResult(), "a DB cannot be monitored");

        // The job for all of FC 1 (58 bytes of code), as STEP 7 sends it: the mask runs from the start to the last statement
        // asked for, the state before and after every statement but the last (BE); the end address is BE, the statement after
        // the range; the answer size is announced.
        int[] fc1 = [0x00, 0x04, 0x06, 0x0A, 0x0C, 0x0E, 0x12, 0x16, 0x1C, 0x1E, 0x22, 0x26, 0x2A, 0x2E, 0x30, 0x34, 0x38];
        var job = S7CommConnection.BlockStatusJob(0x0C, 1, fc1, 0x38, 0x3A, S7CommStatusRegisters.Accumulators);
        c.Eq("001C003800000001000000D4000100010001000100010600000C000100000038", Convert.ToHexString(job.AsSpan(0, 32)), "job parameters");
        c.Eq(4 + 28 + 56, job.Length, "mask up to the statement at 16#34");
        c.Eq(17, Enumerable.Range(0, 28).Count(w => job[32 + 2 * w] == 0x80 && job[33 + 2 * w] == 0x01), "mask words: before and after the statements");
        c.Eq("0000", Convert.ToHexString(job.AsSpan(32 + 2 * 2, 2)), "no word inside L #PAR1");
        var part = S7CommConnection.BlockStatusJob(0x0C, 1, fc1[4..10], 0x22, 0x3A, S7CommStatusRegisters.AddressRegister1);
        c.Eq("0022", Convert.ToHexString(part.AsSpan(4 + 26, 2)), "end: the statement after the part");
        c.Eq(4 + 28 + 22, part.Length, "mask from the start address to the last statement of the part");
        c.Eq("0040", Convert.ToHexString(part.AsSpan(4 + 6, 2)), "answer size: 7 lines of 8 bytes and the header");
        c.Eq("8002", Convert.ToHexString(part.AsSpan(32 + 2 * 10, 2)), "word of the statement at 16#1E");
        c.Eq("0000", Convert.ToHexString(part.AsSpan(32 + 2 * 3, 2)), "no word inside T LD 0");
        c.Eq("OB1: possible, 3 status jobs for 47 statements, RUN, cycle 15 ms", new S7CommMonitorAssessment("OB", 1, true, null, 3, 47, "RUN", 1, 15).ToString(), "assessment");
        c.Eq("FC100: not possible, the block is know-how protected, STOP", new S7CommMonitorAssessment("FC", 100, false, "the block is know-how protected", 0, 0, "STOP", null, null).ToString(), "assessment: not possible");        var (before, lines) = S7CommConnection.ParseBlockStatus(Convert.FromHexString("00040008010000010004008600000000"), S7CommStatusRegisters.AddressRegister1);
        c.Eq(4, before?.Address ?? -1, "before");
        c.Eq(0, lines.Count, "no statement ran");
        c.Done();
    }

    [Test]
    public static void CallEnvironmentOfProgramStatus()
    {
        var c = new Check("S7comm program status in a call environment");
        // the conditions as the STL editor sends them to the CPU
        string Hex(S7CommCallEnvironment e) => Convert.ToHexString(e.Encode());
        static bool Refused(Action a)
        {
            try { a(); return false; }
            catch (ArgumentException) { return true; }
        }
        c.Eq("0002000A00000002", Hex(new S7CommCallEnvironment { InstanceDataBlock = 2 }), "instance data block");
        c.Eq("00020A0A00070003", Hex(new S7CommCallEnvironment { DataBlock = 7, InstanceDataBlock = 3 }), "data block and instance data block");
        c.Eq("0000000100080001", Hex(new S7CommCallEnvironment { CallPath = ["OB1"] }), "call path of one block");
        c.Eq("00000002000C007B000E000A", Hex(new S7CommCallEnvironment { CallPath = ["FC123", "fb 10"] }), "call path, the direct caller first");
        c.Eq("call path FC123, FB10 / DB 7, DI 3",
            new S7CommCallEnvironment { CallPath = ["FC123", "FB10"] } + " / " + new S7CommCallEnvironment { DataBlock = 7, InstanceDataBlock = 3 }, "as text");
        c.True(Refused(() => new S7CommCallEnvironment().Encode()), "an empty environment");
        c.True(Refused(() => new S7CommCallEnvironment { CallPath = ["OB1"], DataBlock = 1 }.Encode()), "both kinds at once");
        c.True(Refused(() => new S7CommCallEnvironment { CallPath = ["DB1"] }.Encode()), "a data block in the call path");
        // the condition follows the parameter part, which marks it; the mask comes after it
        int[] fc1 = [0x00, 0x04, 0x06];
        var job = S7CommConnection.BlockStatusJob(0x0E, 1, fc1, 0x08, 0x0A, S7CommStatusRegisters.Accumulators, new S7CommCallEnvironment { InstanceDataBlock = 2 }.Encode());
        c.Eq("0024000A", Convert.ToHexString(job.AsSpan(0, 4)), "parameter part of 36 bytes");
        c.Eq("0601", Convert.ToHexString(job.AsSpan(4 + 18, 2)), "condition given");
        c.Eq("0002000A00000002", Convert.ToHexString(job.AsSpan(4 + 28, 8)), "condition");
        c.Eq("8001", Convert.ToHexString(job.AsSpan(4 + 36, 2)), "mask after the condition");
        c.Done();
    }

    [Test]
    public static void OperatingStateStream()
    {
        var c = new Check("S7comm operating state as a stream");
        using var plc = Connect();
        using var stop = new CancellationTokenSource();
        var e = plc.WatchOperatingStateAsync(TimeSpan.FromMilliseconds(10), stop.Token).GetAsyncEnumerator(stop.Token);
        c.True(e.MoveNextAsync().AsTask().GetAwaiter().GetResult(), "first reading");
        c.Eq("RUN", e.Current.OperatingState, "operating state");
        c.Eq("RUN-P", e.Current.ModeSelector, "mode selector");
        c.Eq(null, e.Current.Previous, "no state before the first reading");
        stop.Cancel();
        e.DisposeAsync().AsTask().GetAwaiter().GetResult();
        plc.Family = S7CommFamily.S7_1500;
        Assert.Throws<PlcOperationNotSupportedException>(
            () => plc.WatchOperatingStateAsync().GetAsyncEnumerator().MoveNextAsync().AsTask().GetAwaiter().GetResult(), "not offered on an S7-1500");
        c.Done();
    }

    /// <summary>FC200 with KNOW_HOW_PROTECT as uploaded from PLCSIM V5.4: block security 3 in the header.</summary>
    const string ProtectedFc200 = "70700101010C00C80000005C000000030339AD323D4E0339AD353D4E0008000600000006C000D880650001000000000000000100040000000000000000000000000000000000000000000000000000000100C26D0000000000000000";

    [Test]
    public static void KnowHowProtection()
    {
        var c = new Check("S7comm know-how protected block");
        var bytes = Convert.FromHexString(ProtectedFc200);
        var b = Mc7Block.Parse(bytes);
        c.Eq("FC", b.Type, "type");
        c.Eq(200, b.Number, "number");
        c.True(b.IsKnowHowProtected, "know-how protection from the block security");
        c.Eq(0, b.Decode().Count, "no statements of a protected block");
        bytes[15] = 0;
        var open = Mc7Block.Parse(bytes);
        c.True(!open.IsKnowHowProtected, "security 0: not protected");
        c.Eq("A I 0.0", open.Decode()[0].ToString(), "the same code without protection");
        c.Done();
    }

    [Test]
    public static void Values()
    {
        var c = new Check("S7comm read values");
        using var plc = Connect();
        var addresses = ValueAddresses;
        var v = plc.ReadValuesAsync(addresses).GetAwaiter().GetResult();
        c.Eq(addresses.Length, v.Count, "count");
        c.Eq("16#0000", v[0].Value, "MW0");
        c.Eq("FALSE", v[1].Value, "M1.0");
        c.True(v[2].Value is { Length: 7 } w && w.StartsWith("16#", StringComparison.Ordinal), "DB1.DBW0 (changes in RUN)");
        c.Eq("0", v[4].Value, "IW0:INT");
        c.Eq("S5T#0MS", v[5].Value, "T5");
        c.Eq("object does not exist", v[8].Error, "DB99");
        c.Eq(null, v[8].Value, "DB99 value");
        // DB1 is shorter than 256 bytes
        c.Eq("address out of range", v[10].Error, "STRING[254] beyond DB1");
        c.True(v.Where((_, i) => i is not 8 and not 10).All(x => x.Error is null), "no other errors");
        var bad = plc.ReadValuesAsync(["XYZ1"]).GetAwaiter().GetResult();
        c.True(bad[0].Error is { Length: > 0 }, "bad address");
        c.Done();
    }

    [Test]
    public static void Diagnostics()
    {
        var c = new Check("S7comm diagnostic buffer");
        using var plc = Connect();
        var d = plc.GetDiagnosticsAsync().GetAwaiter().GetResult();
        c.True(d.Count >= 3, "entries");
        c.Eq(1, d[0].Index, "newest first");
        c.Eq(0x4302, d[0].EventId, "STARTUP to RUN");
        c.Eq("Mode change STARTUP to RUN", d[0].Text, "text");
        c.True(d[0].Timestamp is { Year: 2026 }, "time stamp");
        c.Eq(20, d[0].Info.Length, "info hex");
        c.True(d.Any(e => e.EventId == 0x4301), "STOP to STARTUP");

        // OB 35 of the test raises ALARM_S 16#60000001 and ALARM_SQ 16#60000002 with MW 200 as associated value.
        var alarms = plc.GetAlarmsAsync().GetAwaiter().GetResult();
        c.Eq(2, alarms.Count, "alarms");
        c.Eq(0x60000001L, alarms[0].EventId, "ALARM_S number");
        c.True(!alarms[0].IsActive, "ALARM_S gone");
        c.True(alarms[0].IsAcknowledged, "ALARM_S needs no acknowledgement");
        c.Eq(new DateTime(2026, 12, 20, 18, 14, 41, 890), alarms[0].Going, "going time");
        c.Eq("0640", alarms[0].GoingValue, "going value");
        c.Eq("0620", alarms[0].ComingValue, "coming value");
        c.Eq("16#60000001 going 2026-12-20 18:14:41.890 value 16#0640", alarms[0].ToString(), "text");
        c.True(alarms[1].IsActive, "ALARM_SQ coming");
        c.True(!alarms[1].IsAcknowledged, "ALARM_SQ not acknowledged");
        c.Eq("16#60000002 coming not acknowledged 2026-12-20 18:14:41.890 value 16#0640", alarms[1].ToString(), "text SQ");
        c.Eq(0, S7CommConnection.ParseAlarms([0x00, 0x01, 0x0A, 0x00, 0x00, 0x00]).Count, "no alarms");
        c.Done();
    }

    [Test]
    public static void Addresses()
    {
        var c = new Check("S7comm addresses");
        void A(string text, S7Area area, int db, int b, int bit, int size)
        {
            var a = S7Address.Parse(text);
            c.Eq($"{area} {db} {b} {bit} {size}", $"{a.Area} {a.DbNumber} {a.Byte} {a.Bit} {a.Size}", text);
        }
        A("DB1.DBX0.1", S7Area.DataBlock, 1, 0, 1, 1);
        A("db10.dbw4", S7Area.DataBlock, 10, 4, -1, 2);
        A("DB2.DBD8:REAL", S7Area.DataBlock, 2, 8, -1, 4);
        A("DI3.DIB2", S7Area.InstanceDataBlock, 3, 2, -1, 1);
        A("MW10", S7Area.Flags, 0, 10, -1, 2);
        A("M1.7", S7Area.Flags, 0, 1, 7, 1);
        A("EW2", S7Area.Inputs, 0, 2, -1, 2);
        A("IW2", S7Area.Inputs, 0, 2, -1, 2);
        A("I0.0", S7Area.Inputs, 0, 0, 0, 1);
        A("AB0", S7Area.Outputs, 0, 0, -1, 1);
        A("QD4", S7Area.Outputs, 0, 4, -1, 4);
        A("PEW256", S7Area.Peripheral, 0, 256, -1, 2);
        A("PIW256", S7Area.Peripheral, 0, 256, -1, 2);
        A("PQB0", S7Area.Peripheral, 0, 0, -1, 1);
        A("T5", S7Area.Timer, 0, 5, -1, 2);
        A("Z3", S7Area.Counter, 0, 3, -1, 2);
        A("C3", S7Area.Counter, 0, 3, -1, 2);
        A("DB1.DBB10:STRING[20]", S7Area.DataBlock, 1, 10, -1, 22);
        A("DB1.DBB10:DT", S7Area.DataBlock, 1, 10, -1, 8);
        foreach (var bad in new[] { "DB1.DBX0", "M1", "PE1.0", "MW", "DB1.DBW0:STRING[5]", "X1", "DB.DBW0" })
            H.Throws<FormatException>(c, () => S7Address.Parse(bad), bad);
        H.Bytes(c, H.Bytes("120A1001 0001 0001 84 000001"), S7Address.Parse("DB1.DBX0.1").Item(0, 1), "bit item");
        H.Bytes(c, H.Bytes("120A1002 0004 0000 83 000050"), S7Address.Parse("MD10").Item(0, 4), "MD10 item");
        H.Bytes(c, H.Bytes("120A101D 0001 0000 1D 000005"), S7Address.Parse("T5").Item(0, 2), "timer item");
        c.Done();
    }

    [Test]
    public static void ValueFormats()
    {
        var c = new Check("S7comm value formats");
        string F(string address, string hex) => S7Values.Format(S7Address.Parse(address), H.Bytes(hex));
        c.Eq("-2", F("MW0:INT", "FFFE"), "INT");
        c.Eq("100000", F("MD0:DINT", "000186A0"), "DINT");
        c.Eq("1.5", F("MD0:REAL", "3FC00000"), "REAL");
        c.Eq("S5T#2S500MS", F("MW0:S5TIME", "0250"), "S5TIME 10 ms base");
        c.Eq("S5T#2H46M30S", F("T1", "3999"), "S5TIME 10 s base");
        c.Eq("T#1D2H3M4S5MS", F("MD0:TIME", "059707C5"), "TIME");
        c.Eq("T#-1S", F("MD0:TIME", "FFFFFC18"), "negative TIME");
        c.Eq("D#2026-12-20", F("MW0:DATE", "34BE"), "DATE");
        c.Eq("TOD#12:30:00.250", F("MD0:TOD", "02AEA63A"), "TOD");
        c.Eq("DT#2026-12-20-14:28:49.123", F("DB1.DBB0:DT", "2612201428491231"), "DT");
        c.Eq("'AB'", F("DB1.DBB0:STRING[4]", "04024142 0000"), "STRING");
        c.Eq("'x'", F("MB0:CHAR", "78"), "CHAR");
        c.Eq("TRUE", F("M0.0", "01"), "BOOL");
        c.Eq("16#0A0B", F("MW0", "0A0B"), "WORD");
        c.Done();
    }

    [Test]
    public static void Codecs()
    {
        var c = new Check("S7comm PDU, password, time stamps, family");
        var pdu = new S7Pdu { Type = S7PduType.Job, Reference = 0x1234, Parameter = [0x04, 0x01], Data = [] };
        H.Bytes(c, H.Bytes("32010000 1234 0002 0000 0401"), pdu.Encode(), "job");
        var ack = S7Pdu.Decode(H.Bytes("32030000 0001 0002 0000 D209 1F00"));
        c.Eq(0xD2, (int)ack.ErrorClass, "error class");
        c.Eq(0x09, (int)ack.ErrorCode, "error code");
        H.Bytes(c, H.Bytes("1F00"), ack.Parameter, "parameter");
        H.Throws<InvalidDataException>(c, () => S7Pdu.Decode(H.Bytes("3201000000010010")), "too short");
        H.Bytes(c, H.Bytes("1417 0262 7717 0262"), S7CommConnection.EncodePassword("ABC"), "password ABC");
        c.Eq(8, S7CommConnection.EncodePassword("123456789").Length, "password length");
        c.Eq(new DateTime(2026, 12, 20, 10, 21, 52, 931), Mc7Block.Timestamp(H.Bytes("0239 59A3 3D4E")), "MC7 time stamp");
        c.Eq(null, Mc7Block.Timestamp(H.Bytes("0000 0000 0000")), "no time stamp");
        c.Eq(S7CommFamily.S7_300, S7CommTexts.Family("6ES7 315-2EH14-0AB0"), "S7-300");
        c.Eq(S7CommFamily.S7_400, S7CommTexts.Family("6ES7 416-3ES07-0AB0"), "S7-400");
        c.Eq(S7CommFamily.Et200Cpu, S7CommTexts.Family("6ES7 151-8AB01-0AB0"), "ET 200S CPU");
        c.Eq(S7CommFamily.S7_1500, S7CommTexts.Family("6ES7 516-3AN02-0AB0"), "S7-1500");
        c.Eq("STOP", S7CommTexts.OperatingState(0x04), "STOP");
        c.Eq("RUN", S7CommTexts.OperatingState(0x08), "RUN");
        c.Eq("STARTUP", S7CommTexts.OperatingState(0x06), "STARTUP");
        H.Bytes(c, [1, 0x22], TcpS7Channel.DestinationTsap(S7CommConnectionType.ProgrammingDevice, 1, 2), "TSAP rack 1 slot 2");
        c.Eq("Event 16#7FFF", S7CommEvents.Text(0x7FFF), "unknown event");
        c.Eq(true, S7CommEvents.Incoming(0x3961), "incoming");
        c.Eq(false, S7CommEvents.Incoming(0x3861), "outgoing");
        c.Eq(null, S7CommEvents.Incoming(0x4302), "no direction");
        c.Done();
    }
}
