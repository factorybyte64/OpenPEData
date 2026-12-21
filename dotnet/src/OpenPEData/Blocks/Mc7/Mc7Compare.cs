using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenPEData.Blocks.Mc7;

/// <summary>What a block comparison looks at: time stamps of code and interface, code length and checksum. Online blocks
/// give it from their head data, offline blocks from the project.</summary>
/// <param name="Type">OB, FB, FC, DB, SDB, SFC or SFB.</param>
/// <param name="Number">Block number.</param>
/// <param name="CodeTimestamp">Time stamp of the code.</param>
/// <param name="InterfaceTimestamp">Time stamp of the interface.</param>
/// <param name="Mc7Length">Code or data length in bytes.</param>
/// <param name="Checksum">Checksum of the compiled block; 0 when unknown.</param>
public sealed record Mc7BlockStamp(string Type, int Number, DateTime? CodeTimestamp, DateTime? InterfaceTimestamp, int Mc7Length, int Checksum)
{
    /// <summary>The stamp of a block read from a CPU or a file.</summary>
    public static Mc7BlockStamp Of(Mc7Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return new(block.Type, block.Number, block.CodeTimestamp, block.InterfaceTimestamp, block.Mc7Length, block.Checksum);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Type}{Number}";
}

/// <summary>Result of comparing a block online and offline.</summary>
public enum Mc7CompareState
{
    /// <summary>Time stamps, length and checksum agree.</summary>
    Same,

    /// <summary>The block exists on both sides but differs.</summary>
    Different,

    /// <summary>The block exists only in the CPU.</summary>
    OnlineOnly,

    /// <summary>The block exists only offline.</summary>
    OfflineOnly,
}

/// <summary>One block of a comparison.</summary>
/// <param name="Type">Block type.</param>
/// <param name="Number">Block number.</param>
/// <param name="State">Same, different, only online or only offline.</param>
/// <param name="Differences">What differs, e.g. "code time stamp", "interface time stamp", "length", "checksum".</param>
/// <param name="Online">The online stamp, null when only offline.</param>
/// <param name="Offline">The offline stamp, null when only online.</param>
public sealed record Mc7CompareResult(string Type, int Number, Mc7CompareState State, IReadOnlyList<string> Differences,
    Mc7BlockStamp? Online, Mc7BlockStamp? Offline)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Type}{Number}";
}

/// <summary>A line of a detail comparison.</summary>
/// <param name="Kind">' ' same, '-' only online, '+' only offline.</param>
/// <param name="Text">The line.</param>
public sealed record Mc7DiffLine(char Kind, string Text);

/// <summary>Online/offline comparison of blocks, as the comparison of STEP 7: by the time stamps of code and interface,
/// the code length and, when both sides know it, the checksum.</summary>
public static class Mc7Compare
{
    private static readonly string[] Order = ["OB", "FB", "FC", "DB", "SDB", "SFB", "SFC"];

    /// <summary>Compares the blocks of a CPU with the blocks of a project. The result lists every block of either side,
    /// ordered by type (OB, FB, FC, DB, SDB, SFB, SFC) and number.</summary>
    public static IReadOnlyList<Mc7CompareResult> Compare(IEnumerable<Mc7BlockStamp> online, IEnumerable<Mc7BlockStamp> offline)
    {
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(offline);
        var on = online.GroupBy(b => (b.Type, b.Number)).ToDictionary(g => g.Key, g => g.First());
        var off = offline.GroupBy(b => (b.Type, b.Number)).ToDictionary(g => g.Key, g => g.First());
        var results = new List<Mc7CompareResult>();
        foreach (var key in on.Keys.Union(off.Keys))
        {
            on.TryGetValue(key, out var a);
            off.TryGetValue(key, out var b);
            if (a is null)
                results.Add(new(key.Type, key.Number, Mc7CompareState.OfflineOnly, [], null, b));
            else if (b is null)
                results.Add(new(key.Type, key.Number, Mc7CompareState.OnlineOnly, [], a, null));
            else
            {
                var diff = Differences(a, b);
                results.Add(new(key.Type, key.Number, diff.Count == 0 ? Mc7CompareState.Same : Mc7CompareState.Different, diff, a, b));
            }
        }
        return [.. results.OrderBy(r => Array.IndexOf(Order, r.Type) is var i and >= 0 ? i : Order.Length).ThenBy(r => r.Type, StringComparer.Ordinal).ThenBy(r => r.Number)];
    }

    private static List<string> Differences(Mc7BlockStamp a, Mc7BlockStamp b)
    {
        var diff = new List<string>();
        if (!SameTime(a.CodeTimestamp, b.CodeTimestamp)) diff.Add("code time stamp");
        if (!SameTime(a.InterfaceTimestamp, b.InterfaceTimestamp)) diff.Add("interface time stamp");
        if (a.Mc7Length != b.Mc7Length) diff.Add("length");
        if (a.Checksum != 0 && b.Checksum != 0 && a.Checksum != b.Checksum) diff.Add("checksum");
        return diff;
    }

    // Both sides store milliseconds; null on one side only counts as a difference.
    private static bool SameTime(DateTime? a, DateTime? b) => a is null || b is null ? a == b : Math.Abs((a.Value - b.Value).TotalMilliseconds) < 1;

    /// <summary>Line by line comparison (longest common subsequence) of the online and the offline text of a block,
    /// e.g. its statement list or its interface.</summary>
    public static IReadOnlyList<Mc7DiffLine> DiffLines(IReadOnlyList<string> online, IReadOnlyList<string> offline)
    {
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(offline);
        int n = online.Count, m = offline.Count;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = online[i] == offline[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var lines = new List<Mc7DiffLine>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (online[x] == offline[y])
            {
                lines.Add(new(' ', online[x]));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
                lines.Add(new('-', online[x++]));
            else
                lines.Add(new('+', offline[y++]));
        }
        while (x < n) lines.Add(new('-', online[x++]));
        while (y < m) lines.Add(new('+', offline[y++]));
        return lines;
    }
}
