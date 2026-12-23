using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Values;

/// <summary>One item of a read request.</summary>
/// <param name="Count">Elements of an array that is read as one item; null for a single value.</param>
/// <param name="StringLength">Declared length of a string.</param>
internal sealed record ReadItem(string Name, string DataType, int Softdatatype, ItemAddress Address, int? Count, uint? StringLength)
{
    /// <summary>Bytes of the address in the request.</summary>
    public int RequestSize { get; } = SizeOf(Address);

    private static int SizeOf(ItemAddress address)
    {
        var w = new S7Writer();
        address.Serialize(w);
        return w.Length;
    }

    /// <summary>About the number of bytes the value takes in the answer.</summary>
    public long AnswerSize => (Count ?? 1L) * Math.Max(1, Softdatatype switch
    {
        19 => (StringLength ?? 254) + 2,
        62 => 2 * ((StringLength ?? 254) + 2),
        _ => DbReader.SizeOf(Softdatatype),
    });
}

/// <summary>What a requested name stands for: its items, or why it was not found.</summary>
internal sealed record ReadTarget(IReadOnlyList<ReadItem> Items, string? Error);

/// <summary>What one read request may hold.</summary>
/// <param name="Items">Number of addresses.</param>
/// <param name="AddressBytes">Length of all addresses.</param>
internal sealed record ReadLimits(int Items, int AddressBytes);

/// <summary>
/// Reads variables by name again and again. The names are resolved once and kept. The address carries the checksum of the
/// symbol, so the CPU refuses it after the variable was changed; such a variable is resolved anew, at most once per
/// <see cref="ResolveInterval"/>.
/// </summary>
/// <param name="request">One read request.</param>
/// <param name="resolve">Resolves names from the current program of the CPU, one target per name.</param>
/// <param name="limits">What one request may hold.</param>
internal sealed class VariableReader(
    Func<IReadOnlyList<ItemAddress>, CancellationToken, Task<MultiVariablesResponse>> request,
    Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<ReadTarget>>> resolve,
    ReadLimits limits, TimeProvider time)
{
    public static readonly TimeSpan ResolveInterval = TimeSpan.FromSeconds(10);

    // Splits long lists; the CPU works on one request over several cycles.
    private const long MaxAnswerSize = 16 * 1024;

    private readonly Dictionary<string, (ReadTarget Target, long ResolvedAt)> _known = new(StringComparer.Ordinal);

    /// <param name="nextStep">Called before each request; the time limit holds for one request.</param>
    public async Task<IReadOnlyList<OnlineValue>> ReadAsync(IReadOnlyList<string> names, Action nextStep, CancellationToken ct)
    {
        await ResolveAsync([.. names.Where(n => !_known.ContainsKey(n)).Distinct(StringComparer.Ordinal)]).ConfigureAwait(false);
        var values = await ReadKnownAsync(names).ConfigureAwait(false);
        var stale = names.Where((n, i) => values[i].Any(v => !v.Succeeded) && time.GetElapsedTime(_known[n].ResolvedAt) >= ResolveInterval)
            .Distinct(StringComparer.Ordinal).ToList();
        if (stale.Count > 0)
        {
            await ResolveAsync(stale).ConfigureAwait(false);
            values = await ReadKnownAsync(names).ConfigureAwait(false);
        }
        return [.. values.SelectMany(v => v)];

        async Task ResolveAsync(IReadOnlyList<string> unknown)
        {
            if (unknown.Count == 0) return;
            nextStep();
            var targets = await resolve(unknown, ct).ConfigureAwait(false);
            for (int i = 0; i < unknown.Count; i++) _known[unknown[i]] = (targets[i], time.GetTimestamp());
        }

        async Task<OnlineValue[][]> ReadKnownAsync(IReadOnlyList<string> wanted)
        {
            var targets = wanted.Select(n => _known[n].Target).ToList();
            var read = new Queue<OnlineValue>();
            foreach (var part in Split(targets.SelectMany(t => t.Items)))
            {
                nextStep();
                var answer = await request([.. part.Select(i => i.Address)], ct).ConfigureAwait(false);
                for (int i = 0; i < part.Count; i++) read.Enqueue(ToValue(part[i], (uint)i + 1, answer));
            }
            return [.. targets.Select((t, i) => t.Error is { } error
                ? [new OnlineValue(wanted[i], "", null, error)]
                : t.Items.Select(_ => read.Dequeue()).ToArray())];
        }
    }

    internal IEnumerable<IReadOnlyList<ReadItem>> Split(IEnumerable<ReadItem> items)
    {
        var part = new List<ReadItem>();
        long size = 0;
        int requestSize = 0;
        foreach (var item in items)
        {
            if (part.Count > 0 && (part.Count >= limits.Items || requestSize + item.RequestSize > limits.AddressBytes || size + item.AnswerSize > MaxAnswerSize))
            {
                yield return part;
                part = [];
                size = 0;
                requestSize = 0;
            }
            part.Add(item);
            size += item.AnswerSize;
            requestSize += item.RequestSize;
        }
        if (part.Count > 0) yield return part;
    }

    internal static OnlineValue ToValue(ReadItem item, uint number, MultiVariablesResponse answer)
    {
        OnlineValue Failed(string error) => new(item.Name, item.DataType, null, error);
        if (answer.ErrorOf(number) is { } code)
            return Failed(code == 0 ? "the CPU returned no value" : $"error 0x{code:X}");
        var value = answer.Values[number];
        try
        {
            return new OnlineValue(item.Name, item.DataType, item.Count is { } count
                ? WireValue.Array(value, item.Softdatatype, count)
                : WireValue.Single(value, item.Softdatatype), null) { Softdatatype = item.Softdatatype };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Failed("the value cannot be decoded: " + e.Message);
        }
    }
}
