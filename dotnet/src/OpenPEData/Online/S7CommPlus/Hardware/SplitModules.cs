namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Modules whose channels are distributed to several submodules, for a shared device. Every submodule has a record of its own: the two bytes
/// at the start of the record of the whole module, followed by its own channels only. The layouts are the ones of the whole module.
/// </summary>
internal static class SplitModules
{
    public const int ModuleRecord = 128;
    const int Header = 16;

    /// <summary>The layout of the record of a submodule.</summary>
    /// <param name="Layout">The cut layout.</param>
    /// <param name="Group">Input, Output or Channel.</param>
    /// <param name="First">The first channel of the submodule, counted over the module.</param>
    /// <param name="Channels">The number of its channels; 0 for the reference channel of a module.</param>
    internal sealed record Part(ParameterLayouts.Layout Layout, string Group, int First, int Channels);

    /// <summary>The channels of a kind in the record of the module: position of the first one and size of each, in bits.</summary>
    sealed record Region(string Group, int First, int Count, int Start, int Size, int Header);

    /// <summary>In the ET 200SP the channel numbers continue over the submodules, in the modules of the S7-1500 and the ET 200MP they start again.</summary>
    static bool Continues(string orderNumber) => !Type(orderNumber).StartsWith('5');

    /// <summary>The article number without the first word, which differs for the SIPLUS series.</summary>
    static string Type(string orderNumber) => orderNumber[(orderNumber.IndexOf(' ') + 1)..];

    /// <summary>What has to be taken off the channel numbers of the module for the ones of the submodule.</summary>
    public static int Offset(string orderNumber, Part part) => Continues(orderNumber) || part.Channels == 0 ? 0 : part.First;

    /// <param name="whole">The layout of the whole module.</param>
    /// <param name="wholeLength">The length of its record in bytes.</param>
    /// <param name="orderNumber">The article number of the module.</param>
    /// <param name="number">The number of the record of the submodule.</param>
    /// <param name="length">The length of this record in bytes.</param>
    /// <param name="index">The number of the submodule, from 1.</param>
    public static Part? Cut(ParameterLayouts.Layout whole, int wholeLength, string orderNumber, int number, int length, int index)
    {
        if ((Regions(whole, wholeLength * 8) ?? WithoutSettings(whole, orderNumber)) is not { } regions) return null;
        int before = 0;
        foreach (var r in regions)
        {
            if (r.Size == 0) return null;
            int bits = length * 8 - (r.Group == "Channel" ? Header : r.Header), channels = bits / r.Size;
            bool fits = bits > 0 && bits % r.Size == 0 && channels <= r.Count;
            if (r.Group == "Channel" && r.First > 0)
            {
                if (number == 0 && channels == 1 && fits) return Cut(whole, orderNumber, r, 0, 1) with { Channels = 0 };
                continue;
            }
            if (number != 0 && fits && r.Count % channels == 0 && index > before && index - before <= r.Count / channels) return Cut(whole, orderNumber, r, (index - before - 1) * channels, channels);
            before += r.Count / (fits ? channels : 1);
        }
        return null;
    }

    static List<Region>? Regions(ParameterLayouts.Layout layout, int length)
    {
        var result = new List<Region>();
        foreach (var kind in layout.Blocks.Where(b => b.Group.Length > 0 && b.Fields.Count > 0).GroupBy(b => b.Group))
        {
            int size = kind.Max(b => b.Stride / b.Step), first = kind.Min(b => b.First), end = kind.Max(b => b.First + b.Count * b.Step);
            if (size == 0 || size % 8 != 0 || kind.Any(b => b.Stride / b.Step != size)) return null;
            int start = kind.Min(b => b.Fields.Min(f => f.Bit) - (b.First - first) * size) / 8 * 8;
            result.Add(new(kind.Key, first, end - first, start, size, Header));
        }
        // the fields of a channel do not always begin at its start: the channels fill the record, every kind after a header of its own
        result.Sort((a, b) => a.Start.CompareTo(b.Start));
        int at = 0;
        for (int i = 0; i < result.Count; i++)
        {
            int header = result[i].Group == "Channel" && result[i].First > 0 ? 0 : result.Count == 1 ? length - result[i].Count * result[i].Size : Header;
            if (header is not (0 or Header)) return null;
            result[i] = result[i] with { Start = at + header, Header = header };
            at = result[i].Start + result[i].Count * result[i].Size;
        }
        return result.Count > 0 && at == length ? result : null;
    }

    /// <summary>A digital module without settings: its record only has the headers of the inputs and the outputs and two fixed bytes for every channel.</summary>
    static List<Region>? WithoutSettings(ParameterLayouts.Layout layout, string orderNumber)
    {
        byte[] data = layout.Constant;
        if (data.Length < 4 || layout.Blocks.Any(b => b.Fields.Count > 0) || !Type(orderNumber).StartsWith("52", StringComparison.Ordinal)) return null;
        var result = new List<Region>();
        for (int at = 0, next; at < data.Length; at = next)
        {
            for (next = at + 2; next + 1 < data.Length && (data[next] != data[0] || data[next + 1] != data[1]); next += 2) { }
            if (next + 1 >= data.Length) next = data.Length;
            result.Add(new(Type(orderNumber)[2] == '2' || result.Count > 0 ? "Output" : "Input", 0, (next - at - 2) / 2, at * 8 + Header, 16, Header));
        }
        return result;
    }

    static Part Cut(ParameterLayouts.Layout whole, string orderNumber, Region r, int from, int channels)
    {
        int header = r.Group == "Channel" ? Header : r.Header, move = r.Start - header + from * r.Size;
        var part = new Part(whole, r.Group, r.First + from, channels);
        int offset = r.Group == "Channel" ? 0 : Offset(orderNumber, part);
        var blocks = new List<ParameterLayouts.Block>();
        foreach (var b in whole.Blocks)
        {
            if (b.Group.Length == 0)
            {
                var own = new ParameterLayouts.Block();
                own.Fields.AddRange(b.Fields.Where(f => f.Bit >= r.Start - r.Header && f.Bit + f.Bits <= r.Start).Select(f => f with { Bit = f.Bit - r.Start + r.Header }));
                blocks.Add(own);
                continue;
            }
            if (b.Group != r.Group) continue;
            for (int i = 0; i < b.Count; i++)
            {
                // a setting that stands once for several channels is in the record of each of them
                int channel = b.First - r.First + i * b.Step, lo = Math.Max(channel, from), hi = Math.Min(channel + b.Step, from + channels);
                if (lo >= hi) continue;
                var own = new ParameterLayouts.Block { Group = b.Group, First = r.First + lo - offset, Count = 1, Step = hi - lo, Stride = (hi - lo) * r.Size };
                own.Fields.AddRange(b.Fields.Select(f => f with { Bit = f.Bit + i * b.Stride + (lo - channel) * r.Size - move }));
                blocks.Add(own);
            }
        }
        byte[] constant = [];
        if (whole.Constant.Length > 0)
        {
            int at = r.Start / 8, first = at + from * r.Size / 8;
            constant = [.. r.Header == 0 && header > 0 ? whole.Constant[..(header / 8)] : whole.Constant[(at - header / 8)..at], .. whole.Constant[first..(first + channels * r.Size / 8)]];
        }
        return part with { Layout = new ParameterLayouts.Layout(whole.Complete, blocks) { Constant = constant } };
    }

    /// <summary>The digital modules with 64 channels have no settings and no bytes for the channels; they can only be divided into submodules with eight.</summary>
    public static Part? WithoutChannelData(ParameterLayouts.Layout whole, int length, int index, bool outputs)
    {
        // the module with 32 inputs and 32 outputs has the same header twice
        if (length != 2 || whole.Constant is not ([_, _] or [_, _, _, _]) || !whole.Constant[..2].SequenceEqual(whole.Constant[^2..]) || whole.Blocks.Any(b => b.Fields.Count > 0)) return null;
        return new(new ParameterLayouts.Layout(whole.Complete, []) { Constant = whole.Constant[..2] }, outputs ? "Output" : "Input", (index - 1) * 8, 8);
    }

    /// <summary>A copy of the outputs or inputs of a module for another controller: a submodule without channels of its own.</summary>
    public static bool IsCopy(Protocol.PObject o) => o.ClassId == HardwareIds.IoSubmodule && !o.Records().Any()
        && HardwareObject.Properties(o.Bytes(HardwareIds.SubmoduleProperties)).TryGetValue(15, out string? channels) && channels.Length == 0;

    static bool IsAnalog(string orderNumber) => Type(orderNumber) is ['5', '3', ..] or ['1', '3', '4' or '5', ..];

    /// <summary>The number of input bytes the values of the channels take.</summary>
    public static int InputBytes(string orderNumber, Part part) => part.Group == "Output" ? 0 : IsAnalog(orderNumber) ? part.Channels * 2 : (part.Channels + 7) / 8;

    /// <summary>The distribution of the channels, as "4 × 8 DI" for four submodules with eight inputs each.</summary>
    public static string Distribution(string orderNumber, IEnumerable<Part> parts)
    {
        bool analog = IsAnalog(orderNumber);
        return string.Join(", ", parts.Where(p => p.Channels > 0).GroupBy(p => (p.Group, p.Channels)).Select(g => $"{g.Count()} × {g.Key.Channels} {(analog ? "A" : "D")}{(g.Key.Group == "Output" ? "O" : "I")}"));
    }
}
