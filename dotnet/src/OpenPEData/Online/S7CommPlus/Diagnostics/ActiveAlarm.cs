using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>
/// A pending alarm of the CPU's alarm subsystem (Explore RID 8 with request id 2667, objects
/// "ExplDai_n", class 2681). System diagnostic alarms (hardware faults) carry their complete texts
/// from the CPU in all project languages (attribute 2715: sparse array, key = LCID &lt;&lt; 16 | text no.),
/// so no TIA text database is needed for them.
/// <code>
///  2670 LWord   CPU alarm id
///  2673 struct 0xD91 "coming": 3474 state, 3475 timestamp (ns UTC), 3476 associated values (blobs), 3646 ack time
///  2677 struct 0xD91 "going"
///  2715 texts: 1 = info text (short name / order no.), 2 = alarm text, 3 = station/source
/// </code>
/// The second associated value of a system diagnostic alarm has the layout of a diagnostic buffer
/// record from byte 12 on (event id, …, source object).
/// </summary>
internal sealed class ActiveAlarm
{
    public string ObjectName { get; init; } = "";
    public uint RelId { get; init; }
    public ulong AlarmId { get; init; }
    public DateTime? ComingUtc { get; init; }
    public DateTime? GoingUtc { get; init; }
    public int ComingState { get; init; }
    public int? Priority { get; init; }
    /// <summary>Texts by LCID (0x0407 German, 0x0409 English …) and text number.</summary>
    public Dictionary<(int lcid, int no), string> Texts { get; } = new();
    public List<byte[]> AssociatedValues { get; } = new();

    public ushort? EventId => AssociatedValues.FirstOrDefault(v => v.Length >= 12) is { } v ? (ushort)((v[0] << 8) | v[1]) : null;

    public string? Text(int no, int lcid = 0x0409)
    {
        if (Texts.TryGetValue((lcid, no), out var t)) return t;
        return Texts.Where(k => k.Key.no == no).Select(k => k.Value).FirstOrDefault();
    }

    /// <summary>
    /// Text with associated values inserted. Program alarms (e.g. GRAPH interlock "S@1%03d@") carry
    /// placeholders <c>@n[T]%fmt@</c>; value n is associated value n (index 0 is a header such as
    /// 01020001), read as a big-endian integer. %d/%u (with width, e.g. %03d), %X and %s are supported.
    /// </summary>
    public string? FormattedText(int no, int lcid = 0x0409)
    {
        var t = Text(no, lcid);
        if (t is null) return null;
        return System.Text.RegularExpressions.Regex.Replace(t, @"@(\d+)([A-Z]?)%([^@]*)@", m =>
        {
            int n = int.Parse(m.Groups[1].Value);
            if (n >= AssociatedValues.Count || AssociatedValues[n].Length == 0) return m.Value;
            var b = AssociatedValues[n];
            string fmt = m.Groups[3].Value;
            if (fmt.EndsWith("s")) return Encoding.UTF8.GetString(b).TrimEnd('\0');
            if (b.Length > 8) return Convert.ToHexString(b);
            long v = 0;
            foreach (byte x in b) v = (v << 8) | x;
            if (fmt.StartsWith("t#")) return v.ToString();
            var fm = System.Text.RegularExpressions.Regex.Match(fmt, @"^(0?)(\d*)([duXx])$");
            if (!fm.Success) return v.ToString();
            int width = fm.Groups[2].Value.Length > 0 ? int.Parse(fm.Groups[2].Value) : 0;
            string r = fm.Groups[3].Value is "X" or "x" ? v.ToString("X") : v.ToString();
            return fm.Groups[1].Value == "0" ? r.PadLeft(width, '0') : r.PadLeft(width);
        });
    }

    public IEnumerable<int> Languages => Texts.Keys.Select(k => k.lcid).Distinct();

    internal static ActiveAlarm FromObject(PObject o)
    {
        var a = o.Attributes;
        DateTime? Ts(PValue? s, out int state, out List<byte[]>? values)
        {
            state = 0; values = null;
            if (s?.Members is not { } m) return null;
            if (m.TryGetValue(3474, out var st) && st.Scalar is not null) state = Convert.ToInt32(st.Scalar);
            if (m.TryGetValue(3476, out var av) && av.Items is { } items) values = items.OfType<byte[]>().ToList();
            if (m.TryGetValue(3475, out var ts) && ts.Scalar is not null)
            {
                ulong ns = Convert.ToUInt64(ts.Scalar);
                if (ns != 0) return DateTime.UnixEpoch.AddTicks((long)(ns / 100));
            }
            return null;
        }
        a.TryGetValue(2673, out var coming);
        a.TryGetValue(2677, out var going);
        var alarm = new ActiveAlarm
        {
            ObjectName = a.TryGetValue(233, out var n) ? n.Scalar as string ?? "" : "",
            RelId = o.RelationId,
            AlarmId = a.TryGetValue(2670, out var id) && id.Scalar is not null ? Convert.ToUInt64(id.Scalar) : 0,
            ComingUtc = Ts(coming, out int cs, out var values),
            GoingUtc = Ts(going, out _, out _),
            ComingState = cs,
            Priority = a.TryGetValue(4079, out var p) && p.Scalar is not null ? Convert.ToInt32(p.Scalar) : null,
        };
        if (values is not null) alarm.AssociatedValues.AddRange(values);
        if (a.TryGetValue(2715, out var texts) && texts.Items is { } ti && texts.SparseKeys is { } keys)
            for (int i = 0; i < ti.Count && i < keys.Count; i++)
                if (ti[i] is byte[] tb)
                    alarm.Texts[((int)(keys[i] >> 16), (int)(keys[i] & 0xFFFF))] = Encoding.UTF8.GetString(tb).TrimEnd('\0');
        return alarm;
    }
}
