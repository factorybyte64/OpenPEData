using OpenPEData.Online;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Values;

namespace OpenPEData.Tests.Online;

/// <summary>Reading and polling single variables: requests, answers, values and the poll loop; no connection.</summary>
public static class OnlineValuesTests
{
    [Test]
    public static void SequenceNumbers()
    {
        var c = new Check("sequence numbers");
        c.True(S7Messages.NextSequence(1) == 2, "next");
        c.True(S7Messages.NextSequence(ushort.MaxValue) == 1, "65535 is followed by 1");
        var request = H.Bytes("31 0000 054C 0000 0007 70000001 34");
        c.True(S7Messages.IsAnswerTo(H.Bytes("32 0000 054C 0000 0007 34 00"), request), "same number");
        c.True(!S7Messages.IsAnswerTo(H.Bytes("32 0000 054C 0000 0006 34 00"), request), "answer to an earlier request");
        c.True(S7Messages.IsAnswerTo(H.Bytes("02 0000"), request), "other messages are passed on");
        c.Done();
    }

    /// <summary>The answer to a request whose caller gave up arrives before the answer to the next request.</summary>
    [Test]
    public static void LateAnswerIsDropped()
    {
        var late = H.Bytes("32 0000 054C 0000 0006 34 00 01 00 07 0001 00");
        var right = H.Bytes("32 0000 054C 0000 0007 34 00 01 00 07 0002 00");
        using var stream = new AnswerStream([.. S7CommPlusFraming.Frame(2, late), .. S7CommPlusFraming.Frame(2, right)]);
        var answer = new S7Session(stream).RequestAsync(2, H.Bytes("31 0000 054C 0000 0007 70000001 34")).GetAwaiter().GetResult();
        Assert.Eq(H.Hex(right), H.Hex(answer), "answer with the number of the request");
    }

    [Test]
    public static void LongRequestsAreSplit()
    {
        var c = new Check("fragments");
        var data = Enumerable.Range(0, 2 * S7CommPlusFraming.MaxFragment + 5).Select(i => (byte)i).ToArray();
        var parts = S7CommPlusFraming.Fragments(2, data).ToList();
        c.Eq(3, parts.Count, "fragments");
        c.Eq("720203DB", H.Hex(parts[0][..4]).ToUpperInvariant(), "header of the first fragment");
        c.Eq(4 + S7CommPlusFraming.MaxFragment, parts[0].Length, "no trailer after the first fragment");
        c.Eq("72020000", H.Hex(parts[2][^4..]).ToUpperInvariant(), "trailer after the last fragment");
        c.True(data.SequenceEqual(parts[0][4..].Concat(parts[1][4..]).Concat(parts[2][4..^4])), "data");
        c.Eq(1, S7CommPlusFraming.Fragments(2, data[..S7CommPlusFraming.MaxFragment]).Count(), "one full fragment");
        using var stream = new AnswerStream([]);
        var session = new S7Session(stream) { IntegrityKey = new byte[24] };
        Assert.Throws<NotSupportedException>(() => session.SendAsync(2, new byte[S7Session.MaxLegacyRequest + 1]).GetAwaiter().GetResult(), "too long without TLS");
        c.Done();
    }

    [Test]
    public static void SymbolChecksums()
    {
        var c = new Check("symbol checksum");
        c.True(SymbolChecksum.OfPath([0x840BB8CB]) == 0x4E659108, "one level");
        c.True(SymbolChecksum.OfPath([0x12914DEE]) == 0xCBF1731B, "array");
        c.True(SymbolChecksum.OfPath([0x176EF137, 0x546F3B48]) == 0xD452DB10, "member of a structure");
        c.Done();
    }

    [Test]
    public static void ReadAnswers()
    {
        var c = new Check("GetMultiVariables answer");
        // item 1: Int array [0, 2]; item 2: refused; item 3: empty value and an error
        var a = MultiVariablesResponse.Parse(H.Bytes("32 0000 054C 0000 003E 34 05" + "01 1007 02 0000 0002" + "03 0000" + "00" + "02 11 03 12 00" + "79 00000000"));
        c.True(a.ErrorOf(1) is null, "item 1 was read");
        c.True(a.ErrorOf(2) == 0x11, "item 2 has an error");
        c.True(a.ErrorOf(3) == 0x12, "the error counts although there is a value");
        c.True(a.ErrorOf(4) == 5, "an item in neither list has the return value of the request");
        var item = Item("a", 5, 2);
        c.Eq("[0, 2]", VariableReader.ToValue(item, 1, a).Text, "array");
        c.Eq("error 0x11", VariableReader.ToValue(item, 2, a).Error, "error");
        c.True(VariableReader.ToValue(Item("a", 5, 3), 1, a).Error is not null, "an array with another number of elements has changed");
        c.True(VariableReader.ToValue(Item("a", 7), 1, a).Error is not null, "a value of another type is an error");
        c.Done();
    }

    static PValue Wire(string hex) => PValue.Deserialize(new S7Reader(H.Bytes(hex)));

    [Test]
    public static void TypedValues()
    {
        var c = new Check("typed values");
        void Single(object value, string text, string hex, int type)
        {
            var v = WireValue.Single(Wire(hex), type);
            c.True(value.Equals(v), $"{text}: {v} ({v.GetType().Name})");
            c.Eq(text, WireValue.Format(v, type), text);
        }
        Single(true, "TRUE", "0001 01", 40);
        Single((short)-5, "-5", "0007 FFFB", 5);
        Single(-1, "-1", "0008 7F", 7);
        Single((ushort)255, "16#00FF", "000B 00FF", 4);
        Single((ushort)255, "255", "0003 00FF", 53);
        Single(1.5f, "1.5", "000E 3FC00000", 8);
        Single("€b", "'€b'", "1002 06 04 02 80 62 00 00", 19);
        Single("äΣ", "WSTRING#'äΣ'", "1003 05 0003 0002 00E4 03A3 0000", 62);
        Single("T#5000MS", "T#5000MS", "0008 A708", 11);
        Single("a", "'a'", "0002 61", 3);
        var bools = (bool[])WireValue.Array(Wire("1001 08 01 00 01 00 00 00 00 00"), 1, 3);
        c.True(bools.SequenceEqual([true, false, true]), "bools are filled up to eight");
        var strings = (string[])WireValue.Array(Wire("1002 08 02 01 61 00 02 02 62 63"), 19, 2);
        c.Eq("a|bc", string.Join("|", strings), "array of strings");
        c.Eq("['a', 'bc']", WireValue.Format(strings, 19), "text of an array");
        c.Done();
    }

    static ReadItem Item(string name, int type, int? count = null) => new(name, "", type, new ItemAddress(0x8A0E0001, 2550), count, null);

    static MultiVariablesResponse Answer(int items, short value, ulong? error = null)
    {
        var numbers = Enumerable.Range(1, items).Select(i => (uint)i).ToList();
        return error is { } e ? new MultiVariablesResponse(e, [], numbers.ToDictionary(i => i, _ => e))
            : new MultiVariablesResponse(0, numbers.ToDictionary(i => i, _ => new PValue { Datatype = S7Datatype.Int, Scalar = value }), []);
    }

    [Test]
    public static void NamesAreResolvedOnceAndAfterAChange()
    {
        var c = new Check("variable reader");
        var time = new ManualTime();
        int resolved = 0, requests = 0;
        ulong? error = null;
        var reader = new VariableReader((a, _) => { requests++; return Task.FromResult(Answer(a.Count, 7, error)); },
            (names, _) =>
            {
                resolved++;
                return Task.FromResult<IReadOnlyList<ReadTarget>>([.. names.Select(n => n == "no" ? new ReadTarget([], "not found") : new ReadTarget([Item(n, 5)], null))]);
            }, new ReadLimits(2, int.MaxValue), time);
        IReadOnlyList<OnlineValue> Read(params string[] names) => reader.ReadAsync(names, () => { }, default).GetAwaiter().GetResult();

        var v = Read("a", "no", "b", "c", "a");
        c.Eq("a,no,b,c,a", string.Join(",", v.Select(x => x.Name)), "order of the request");
        c.Eq("not found", v[1].Error, "a name that is not found");
        c.True(v[0].Value is (short)7 && v[4].Succeeded, "the others are read");
        c.Eq(2, requests, "two requests for four items");
        c.Eq(1, resolved, "resolved once");
        Read("a", "b");
        c.Eq(1, resolved, "names are kept");
        time.Advance(TimeSpan.FromSeconds(60));
        error = 0x11;
        Read("a");
        c.Eq(2, resolved, "a refused variable is resolved anew");
        Read("a");
        Read("a");
        c.Eq(2, resolved, "but not with every reading");
        time.Advance(VariableReader.ResolveInterval);
        error = null;
        c.True(Read("a")[0].Succeeded, "read again");
        c.Done();
    }

    [Test]
    public static void ListsAreSplit()
    {
        var c = new Check("read limits");
        VariableReader Reader(ReadLimits limits) => new((_, _) => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(), limits, TimeProvider.System);
        string Parts(ReadLimits limits, params ReadItem[] items) => string.Join(",", Reader(limits).Split(items).Select(p => p.Count));
        var one = Item("a", 5);
        c.Eq("2,2,1", Parts(new ReadLimits(2, int.MaxValue), one, one, one, one, one), "number of addresses");
        c.Eq("3,1", Parts(new ReadLimits(100, 3 * one.RequestSize), one, one, one, one), "length of the addresses");
        c.Eq("1,1,1", Parts(new ReadLimits(100, int.MaxValue), one, Item("big", 48, 100_000), one), "size of the answer");
        c.Eq("", Parts(new ReadLimits(100, int.MaxValue)), "nothing to read");
        c.Done();
    }

    sealed class Source(Func<int, OnlineValue> read) : IPollSource
    {
        int n;
        public int Closed;
        public Task<IReadOnlyList<OnlineValue>> ReadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<OnlineValue>>([read(++n)]);
        public ValueTask DisposeAsync() { Closed++; return ValueTask.CompletedTask; }
    }

    static OnlineValue Value(int x) => new("a", "DInt", x, null);

    static async Task<List<OnlineSample>> Take(IAsyncEnumerable<OnlineSample> samples, int count)
    {
        var list = new List<OnlineSample>();
        await foreach (var s in samples)
        {
            list.Add(s);
            if (list.Count == count) break;
        }
        return list;
    }

    [Test]
    public static void PollInterval()
    {
        var c = new Check("poll interval");
        var time = new ManualTime();
        var start = time.GetUtcNow().UtcDateTime;
        var source = new Source(n => { time.Advance(TimeSpan.FromMilliseconds(n == 3 ? 250 : 10)); return Value(n); });
        var s = Take(PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(source), new PollOptions { Interval = TimeSpan.FromMilliseconds(100) }, false, time, default), 6).GetAwaiter().GetResult();
        c.Eq("10,110,450,460,560,660", string.Join(",", s.Select(x => (int)(x.TimestampUtc - start).TotalMilliseconds)), "fixed interval, missed readings are left out");
        c.Eq("1,2,3,4,5,6", string.Join(",", s.Select(x => x.Number)), "numbers");
        c.Eq(250, (int)s[2].Duration.TotalMilliseconds, "duration");
        c.Eq(1, source.Closed, "the source is closed");

        var failing = Take(PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(new Source(_ => new OnlineValue("a", "", null, "not found"))),
            new PollOptions { Interval = TimeSpan.Zero }, false, time, default), 3).GetAwaiter().GetResult();
        c.True(failing[2].TimestampUtc - failing[0].TimestampUtc >= TimeSpan.FromSeconds(2), "a pause when nothing can be read");

        var changes = Take(PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(new Source(n => new OnlineValue("a", "", new short[] { 1, (short)(n / 3) }, null))),
            new PollOptions { OnlyChanges = true }, false, time, default), 3).GetAwaiter().GetResult();
        c.Eq("1,3,6", string.Join(",", changes.Select(x => x.Number)), "only changes, also within an array");

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        c.Eq(0, Take(PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(source), new PollOptions(), false, time, stop.Token), 1).GetAwaiter().GetResult().Count, "ends without an exception when canceled");
        c.Done();
    }

    [Test]
    public static void PollConnectsAgain()
    {
        var c = new Check("reconnect");
        var time = new ManualTime();
        var states = new List<PollConnectionState>();
        int connects = 0;
        Task<IPollSource> Connect(CancellationToken _)
        {
            connects++;
            if (connects is 2 or 3) throw new PlcConnectionException("no route");
            if (connects == 5) throw new PlcAccessDeniedException("wrong password");
            return Task.FromResult<IPollSource>(new Source(n => n == 3 ? throw new PlcConnectionException("lost") : Value(n)));
        }
        var options = new PollOptions { Connection = new States(states), MaxReconnectDelay = TimeSpan.FromSeconds(3) };
        var samples = new List<OnlineSample>();
        Assert.Throws<PlcAccessDeniedException>(() => Collect().GetAwaiter().GetResult(), "a refused login ends the polling");
        async Task Collect()
        {
            await foreach (var s in PollLoop.RunAsync(Connect, options, true, time, default)) samples.Add(s);
        }
        c.Eq("1,2,3,4", string.Join(",", samples.Select(s => s.Number)), "the numbers go on");
        c.Eq("1,2,3,ok,1", string.Join(",", states.Select(s => s.IsConnected ? "ok" : s.RetryIn!.Value.TotalSeconds.ToString("0"))), "pauses");
        Assert.Throws<PlcConnectionException>(() => Take(PollLoop.RunAsync(_ => throw new PlcConnectionException("no route"), options, true, time, default), 1).GetAwaiter().GetResult(), "the first connection has to succeed");
        Assert.Throws<PlcConnectionException>(() => Take(PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(new Source(_ => throw new PlcConnectionException("lost"))), options, false, time, default), 1).GetAwaiter().GetResult(), "without reconnecting");
        Assert.Throws<ArgumentOutOfRangeException>(() => new PollOptions { Interval = TimeSpan.FromSeconds(-1) }.Validate(), "negative interval");
        Assert.Throws<ArgumentException>(() => S7CommPlusConnection.CheckVariables(["a", " "]), "empty name");
        c.Done();
    }

    sealed class States(List<PollConnectionState> list) : IProgress<PollConnectionState>
    {
        public void Report(PollConnectionState value) => list.Add(value);
    }

    /// <summary>A clock that moves on by itself when something waits for it.</summary>
    sealed class ManualTime : TimeProvider
    {
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan span) => now += span;
        public override DateTimeOffset GetUtcNow() => now;
        public override long GetTimestamp() => now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime > TimeSpan.Zero) Advance(dueTime);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
            return new Fired();
        }
        sealed class Fired : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Gives prepared answers and drops what is written.</summary>
    sealed class AnswerStream(byte[] answers) : MemoryStream(answers)
    {
        public override void Write(byte[] buffer, int offset, int count) { }
        public override void Write(ReadOnlySpan<byte> buffer) { }
    }
}
