using System;
using System.Collections.Generic;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>
/// A text library stored on the CPU (object class 606 below TextContainer RID 0x72):
/// <c>0x8A37llll</c> "TextLibrary for TextLists" and <c>0x8A36llll</c> "TextLibrary for Alarms",
/// llll = LCID (0x0409 en-US, 0x0407 de-DE; 0x0000 = language independent).
/// <code>
///  attr 609  text pool: 8-byte header, then entries (u16 LE length, UTF-8 text)
///  attr 608  Blob[2]: [0] list directory: 20-byte header, then (u16 LE list id, u32 LE offset into [1])
///                     [1] per list: u32 LE count, then count × (u16 LE text id, u32 LE offset into the pool)
/// </code>
/// The system diagnostic text lists contain the diagnostic buffer texts (key = event id) with
/// placeholders such as <c>@3W%u@</c> (associated value 3 as unsigned) or <c>@3W%t#7W@</c>
/// (associated value 3 looked up in text list 7).
/// </summary>
internal sealed class CpuTextLibrary
{
    public int Lcid { get; init; }
    public Dictionary<int, Dictionary<int, string>> Lists { get; } = new();

    public string? Get(int list, int id) => Lists.TryGetValue(list, out var l) && l.TryGetValue(id, out var t) ? t : null;

    public static CpuTextLibrary Parse(int lcid, byte[] directory, byte[] index, byte[] pool)
    {
        var lib = new CpuTextLibrary { Lcid = lcid };
        string Text(int o)
        {
            if (o + 2 > pool.Length) return "";
            int n = pool[o] | (pool[o + 1] << 8);
            return o + 2 + n <= pool.Length ? Encoding.UTF8.GetString(pool, o + 2, n) : "";
        }
        for (int p = 20; p + 6 <= directory.Length; p += 6)
        {
            int listId = directory[p] | (directory[p + 1] << 8);
            int off = (int)BitConverter.ToUInt32(directory, p + 2);
            if (off + 4 > index.Length) continue;
            int count = (int)BitConverter.ToUInt32(index, off);
            var list = new Dictionary<int, string>();
            for (int i = 0; i < count; i++)
            {
                int e = off + 4 + 6 * i;
                if (e + 6 > index.Length) break;
                int id = index[e] | (index[e + 1] << 8);
                list[id] = Text((int)BitConverter.ToUInt32(index, e + 2));
            }
            lib.Lists[listId] = list;
        }
        return lib;
    }
}
