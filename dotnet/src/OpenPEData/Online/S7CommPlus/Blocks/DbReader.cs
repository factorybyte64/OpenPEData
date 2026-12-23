using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>A DB variable with its location in the whole-DB blob and its decoded value.</summary>
/// <param name="Lids">Access path below DB.ValueActual (2550) for single reads and subscriptions.</param>
internal sealed record DbVariable(string Name, int Softdatatype, char Area, int Offset, int Bit, uint? StrLen, IReadOnlyList<uint> Lids)
{
    public string TypeName => DbReader.SoftdatatypeName(Softdatatype);
    public string? Value { get; set; }

    /// <summary>Checksum of the symbolic path, for the item address.</summary>
    public uint SymbolCrc { get; init; }

    /// <summary>The one-dimensional array of an elementary type this variable is an element of.</summary>
    public DbArray? Array { get; init; }
}

/// <summary>A one-dimensional array of an elementary type; its address is that of an element without the index.</summary>
internal sealed record DbArray(string Name, IReadOnlyList<uint> Lids, int LowerBound, int Count);

/// <summary>Result of reading one DB as a blob.</summary>
internal sealed record DbValues(string DbName, uint DbRelId, uint TypeInfoRelId, ulong LayoutId,
    int ClassicSize, int RetainSize, int VolatileSize, List<DbVariable> Variables, List<string> Problems);

/// <summary>
/// Reads the actual values of a data block in one request (DB.ValueActual 2550 without LID →
/// StructOMS_TypeSafeBLOB with Classic/Retain/Volatile blob) and decodes every variable from the
/// type info (VarTypeList/VarNameList).
/// </summary>
internal static class DbReader
{
    private const uint DbValueActual = 2550;
    private const uint StructOmsTypeSafeBlob = 1533;
    private const uint VariableTypeStructModificationTime = 529;
    private const uint TiTComSize = 1502;
    private const int BBool = 40, Dtl = 67;
    private const byte BitOffsetRetain = 0x80, BitOffsetClassic = 0x08;

    // String/Char hold Windows-1252 bytes; field initializers run before a static
    // constructor body, so register the code-page provider inside the initializer.
    internal static readonly Encoding Cp1252 = GetCp1252();
    private static Encoding GetCp1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    /// <summary>Browse a DB's variables (names, types, blob locations, LID paths) from its type info.</summary>
    public static async Task<(uint tiRelId, ulong layoutId, List<DbVariable> vars, List<string> problems)> BrowseAsync(
        S7CommPlusClient client, BlockInfo db, CancellationToken ct = default)
    {
        var problems = new List<string>();

        // 1) type info RelId of the DB: (DB-RelId, 2550, LID 1) -> RID
        var tiAddr = new ItemAddress(db.RelationId, DbValueActual);
        tiAddr.Lid.Add(1);
        var tiRes = await client.GetMultiVariablesAsync(new[] { tiAddr }, ct).ConfigureAwait(false);
        if (!tiRes.TryGetValue(1, out var tiVal) || tiVal.Scalar is not uint tiRelId || tiRelId == 0)
            throw new System.IO.IOException($"{db.Name}: type info not readable (DB only in load memory?)");
        var (layoutId, vars, problems2) = await BrowseTypeAsync(client, tiRelId, db.Name, ct).ConfigureAwait(false);
        problems.AddRange(problems2);
        return (tiRelId, layoutId, vars, problems);
    }

    /// <summary>
    /// Browse a type info object (a DB's, or an FB's own: its interface names it as <c>BlockRID</c>, 0x93000000 + FB
    /// number on PLCSIM V2.9, the same object an instance DB of that FB uses). Locations are relative to the start of
    /// the instance, so they hold for a global instance DB and for a multi-instance alike.
    /// </summary>
    public static async Task<(ulong layoutId, List<DbVariable> vars, List<string> problems)> BrowseTypeAsync(
        S7CommPlusClient client, uint tiRelId, string name, CancellationToken ct = default)
    {
        var problems = new List<string>();

        // 2) type infos: the DB's and all referenced structs/UDTs/FBs (transitive closure)
        var types = new Dictionary<uint, PObject>();
        var pending = new Stack<uint>();
        pending.Push(tiRelId);
        var explored = new HashSet<uint>();
        while (pending.Count > 0)
        {
            uint rid = pending.Pop();
            if (!explored.Add(rid)) continue;
            var (_, objs) = await client.ExploreAsync(rid, Array.Empty<uint>(), true, ct).ConfigureAwait(false);
            foreach (var o in Flatten(objs))
            {
                if (o.RelationId != 0) types.TryAdd(o.RelationId, o);
                foreach (var e in o.VarTypes ?? new())
                    if (e.Offset.HasRelation && e.Offset.RelationId != 0 && !types.ContainsKey(e.Offset.RelationId) &&
                        !explored.Contains(e.Offset.RelationId))
                        pending.Push(e.Offset.RelationId);
            }
        }

        // 3) variable tree + blob locations
        var root = new Node { Kind = NodeKind.Root, Name = "" };
        if (!types.TryGetValue(tiRelId, out var tiObj)) throw new System.IO.IOException($"{name}: type info 0x{tiRelId:X8} missing");
        AddSubNodes(root, tiObj, types, problems);
        var vars = new List<DbVariable>();
        var origin = new Dictionary<char, int> { ['C'] = 0, ['R'] = 0, ['V'] = 0 };
        foreach (var sub in root.Children) BlobWalk(sub, "", new List<uint>(), new List<uint>(), origin, null, vars, problems);
        ulong expectedLayout = tiObj.Attributes.TryGetValue(VariableTypeStructModificationTime, out var lm) && lm.Scalar is ulong l ? l : 0;
        return (expectedLayout, vars, problems);
    }

    public static async Task<DbValues> ReadAsync(S7CommPlusClient client, BlockInfo db, CancellationToken ct = default)
    {
        var (tiRelId, expectedLayout, vars, problems) = await BrowseAsync(client, db, ct).ConfigureAwait(false);

        // 4) the DB as one blob
        var blobAddr = new ItemAddress(db.RelationId, DbValueActual);
        var blobRes = await client.GetMultiVariablesAsync(new[] { blobAddr }, ct).ConfigureAwait(false);
        if (!blobRes.TryGetValue(1, out var stb) || stb.Members is null || stb.StructId != StructOmsTypeSafeBlob)
            throw new System.IO.IOException($"{db.Name}: unexpected answer to the DB blob read");
        byte[] Blob(uint lid) => stb.Members.TryGetValue(lid, out var v) && v.Scalar is byte[] b ? b : Array.Empty<byte>();
        var blobs = new Dictionary<char, byte[]> { ['C'] = Blob(3), ['R'] = Blob(4), ['V'] = Blob(5) };
        uint descRid = stb.Members.TryGetValue(1, out var d) && d.Scalar is uint dr ? dr : 0;
        ulong layout = stb.Members.TryGetValue(6, out var m6) && m6.Scalar is ulong lv ? lv : 0;
        if (descRid != tiRelId || (expectedLayout != 0 && layout != expectedLayout))
            problems.Add($"Layout does not match the type info (blob 0x{descRid:X8}/{layout}, type info 0x{tiRelId:X8}/{expectedLayout})");

        // 5) decode; an S7-1200 stores every area big-endian
        bool bigEndian = IsS71200(client.SessionPaomString);
        foreach (var v in vars)
        {
            try { v.Value = Decode(blobs[v.Area], v, bigEndian); }
            catch (Exception ex) { v.Value = "#ERR"; problems.Add($"{v.Name}: {ex.Message}"); }
        }
        return new DbValues(db.Name, db.RelationId, tiRelId, layout, blobs['C'].Length, blobs['R'].Length,
            blobs['V'].Length, vars, problems);
    }

    private static IEnumerable<PObject> Flatten(IEnumerable<PObject> objs)
    {
        var stack = new Stack<PObject>(objs);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            yield return o;
            foreach (var c in o.Children) stack.Push(c);
        }
    }

    // ------------------------------------------------------------------ tree (port of FlatBrowser)

    private enum NodeKind { Root, Member, Array, StructArray }

    private sealed class Node
    {
        public NodeKind Kind;
        public string Name = "";
        public int AccessId;
        public VarTypeElement? Vte;
        public readonly List<Node> Children = new();
    }

    private static bool IsStructLike(VarTypeElement vte) => vte.Offset.HasRelation && vte.Softdatatype != Dtl;

    private static void AddSubNodes(Node node, PObject obj, Dictionary<uint, PObject> types, List<string> problems)
    {
        if (obj.VarTypes is null || obj.VarNames is null) return;
        for (int i = 0; i < obj.VarTypes.Count; i++)
        {
            var vte = obj.VarTypes[i];
            var sub = new Node { Kind = NodeKind.Member, Name = i < obj.VarNames.Count ? obj.VarNames[i] : $"?{vte.Lid}", AccessId = (int)vte.Lid, Vte = vte };
            node.Children.Add(sub);
            var oi = vte.Offset;
            if (oi.Is1Dim)
            {
                for (int k = 0; k < oi.ArrayElementCount; k++)
                    AddElement(sub, vte, $"[{k + oi.ArrayLowerBound}]", k, types, problems);
            }
            else if (oi.IsMDim)
            {
                int dims = oi.Dimensions;
                var index = new int[dims];      // index[0] counts the innermost dimension
                // Bool rows of the innermost dimension start on a byte boundary.
                int rowGap = vte.Softdatatype is 1 or BBool && oi.MdimCount[0] % 8 != 0 ? 8 - (int)(oi.MdimCount[0] % 8) : 0;
                int elemId = 0;
                for (uint n = 0; n < oi.ArrayElementCount; n++)
                {
                    var bounds = new string[dims];
                    for (int d = 0; d < dims; d++)
                        bounds[dims - 1 - d] = (index[d] + oi.MdimLower[d]).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    AddElement(sub, vte, "[" + string.Join(",", bounds) + "]", elemId++, types, problems);
                    int carried = 0;
                    while (carried < dims && ++index[carried] >= oi.MdimCount[carried]) index[carried++] = 0;
                    if (carried > 0) elemId += rowGap;
                }
            }
            else if (IsStructLike(vte))
            {
                if (types.TryGetValue(oi.RelationId, out var rel)) AddSubNodes(sub, rel, types, problems);
                else problems.Add($"{sub.Name}: type info 0x{oi.RelationId:X8} missing");
            }
        }
    }

    private static void AddElement(Node arrayNode, VarTypeElement vte, string name, int accessId,
        Dictionary<uint, PObject> types, List<string> problems)
    {
        if (IsStructLike(vte))
        {
            var el = new Node { Kind = NodeKind.StructArray, Name = name, AccessId = accessId, Vte = vte };
            arrayNode.Children.Add(el);
            if (types.TryGetValue(vte.Offset.RelationId, out var rel)) AddSubNodes(el, rel, types, problems);
            else problems.Add($"{arrayNode.Name}{name}: type info 0x{vte.Offset.RelationId:X8} missing");
        }
        else
            arrayNode.Children.Add(new Node { Kind = NodeKind.Array, Name = name, AccessId = accessId, Vte = vte });
    }

    // ------------------------------------------------------------------ blob location

    private static char AreaOf(VarTypeElement vte) =>
        (vte.BitOffsetInfo & BitOffsetClassic) != 0 ? 'C' : (vte.BitOffsetInfo & BitOffsetRetain) != 0 ? 'R' : 'V';

    private static int BoolBit(VarTypeElement vte, char area, bool inStruct)
    {
        if (area == 'C')
            return inStruct ? vte.AttributeFlags & 0x07 : (vte.BitOffsetInfo & 0x70) >> 4;
        if (vte.Softdatatype == 1 && vte.OffsetInfoType != 8) return vte.AttributeFlags & 0x07;
        return vte.BitOffsetInfo & 0x07;
    }

    private static int ElementSize(VarTypeElement vte, char area)
    {
        var oi = vte.Offset;
        if (vte.Softdatatype == 19 && oi.StrLen is uint sl && sl > 0) return area == 'C' ? (int)((sl + 3) & ~1u) : (int)sl + 2;
        if (vte.Softdatatype == 62 && oi.StrLen is uint wl && wl > 0) return 2 * (int)wl + 4;
        return SizeOf(vte.Softdatatype);
    }

    private static void BlobWalk(Node node, string names, List<uint> lids, List<uint> crcs, Dictionary<char, int> b, char? structArea,
        List<DbVariable> vars, List<string> problems)
    {
        lids = node.Kind == NodeKind.StructArray ? new List<uint>(lids) { (uint)node.AccessId, 1 }
             : new List<uint>(lids) { (uint)node.AccessId };
        names = node.Kind is NodeKind.Array or NodeKind.StructArray ? names + node.Name
              : names.Length == 0 ? node.Name : names + "." + node.Name;
        var vte = node.Vte!;
        if (node.Kind == NodeKind.Member) crcs = new List<uint>(crcs) { vte.SymbolCrc };   // an index is no level
        if (node.Kind == NodeKind.StructArray)
        {
            foreach (var sub in node.Children) BlobWalk(sub, names, lids, crcs, b, structArea, vars, problems);
            return;
        }
        var oi = vte.Offset;
        bool inStruct = structArea is not null;
        char area = structArea ?? AreaOf(vte);
        int relative = (int)(structArea == 'C' ? oi.NonOptAddress : oi.OptAddress);
        int start = b[area] + relative;

        if (node.Children.Count == 0)
        {
            if (IsStructLike(vte) && vte.Softdatatype != Dtl) return; // empty struct
            vars.Add(new DbVariable(names, vte.Softdatatype, area, start, BoolBit(vte, area, inStruct), oi.StrLen, lids) { SymbolCrc = SymbolChecksum.OfPath(crcs) });
            return;
        }
        if (oi.FbInstance)
        {
            var nb = new Dictionary<char, int>
            {
                ['C'] = b['C'] + (int)oi.OptAddress, ['R'] = b['R'] + (int)oi.FbRetainOffset, ['V'] = b['V'] + (int)oi.FbVolatileOffset,
            };
            foreach (var sub in node.Children) BlobWalk(sub, names, lids, crcs, nb, null, vars, problems);
            return;
        }
        if (oi.FbArray)
        {
            foreach (var sub in node.Children)
            {
                int k = sub.AccessId;
                var nb = new Dictionary<char, int>
                {
                    ['C'] = b['C'] + (int)oi.OptAddress + k * (int)oi.FbClassicSize,
                    ['R'] = b['R'] + (int)oi.FbRetainOffset + k * (int)oi.FbRetainSize,
                    ['V'] = b['V'] + (int)oi.FbVolatileOffset + k * (int)oi.FbVolatileSize,
                };
                BlobWalk(sub, names, lids, crcs, nb, null, vars, problems);
            }
            return;
        }
        if (oi.Is1Dim || oi.IsMDim)
        {
            if (IsStructLike(vte))
            {
                uint? size = area == 'C' ? oi.StructSizeNonOpt : oi.StructSizeOpt;
                if (size is null) { problems.Add($"{names}: struct array without size"); size = 0; }
                foreach (var sub in node.Children)
                {
                    int el = start + sub.AccessId * (int)size;
                    BlobWalk(sub, names, lids, crcs, new Dictionary<char, int> { ['C'] = el, ['R'] = el, ['V'] = el }, area, vars, problems);
                }
                return;
            }
            var array = oi.Is1Dim ? new DbArray(names, lids, oi.ArrayLowerBound, node.Children.Count) : null;
            uint crc = SymbolChecksum.OfPath(crcs);
            if (area == 'C' && vte.Softdatatype is 1 or BBool)
            {
                foreach (var sub in node.Children)
                    vars.Add(new DbVariable(names + sub.Name, vte.Softdatatype, area, start + sub.AccessId / 8, sub.AccessId % 8, oi.StrLen, new List<uint>(lids) { (uint)sub.AccessId })
                    { SymbolCrc = crc, Array = array });
                return;
            }
            int es = ElementSize(vte, area);
            int bit = BoolBit(vte, area, true);
            foreach (var sub in node.Children)
                vars.Add(new DbVariable(names + sub.Name, vte.Softdatatype, area, start + sub.AccessId * es, bit, oi.StrLen, new List<uint>(lids) { (uint)sub.AccessId })
                    { SymbolCrc = crc, Array = array });
            return;
        }
        foreach (var sub in node.Children)
            BlobWalk(sub, names, lids, crcs, new Dictionary<char, int> { ['C'] = start, ['R'] = start, ['V'] = start }, area, vars, problems);
    }

    // ------------------------------------------------------------------ values

    public static int SizeOf(int sd) => sd switch
    {
        1 or 2 or 3 or 40 or 52 or 55 => 1,
        4 or 5 or 53 or 9 or 12 or 23 or 24 or 28 or 29 or 61 => 2,
        6 or 7 or 8 or 10 or 11 or 54 => 4,
        14 or 48 or 49 or 50 or 51 or 64 or 65 or 66 => 8,
        67 => 12, 20 => 6, 22 => 10,
        >= 128 and <= 134 or 171 => 4,
        >= 144 and <= 156 or >= 160 and <= 164 or 168 or 169 or 170 or 173 or 174 or 175
            or 192 or 193 or 195 or 196 or 197 or 208 or 209 or 210 => 2,
        _ => 0,
    };

    public static string SoftdatatypeName(int sd) => sd switch
    {
        1 => "Bool", 2 => "Byte", 3 => "Char", 4 => "Word", 5 => "Int", 6 => "DWord", 7 => "DInt", 8 => "Real",
        9 => "Date", 10 => "Time_Of_Day", 11 => "Time", 12 => "S5Time", 14 => "Date_And_Time", 19 => "String",
        20 => "Pointer", 22 => "Any", 23 => "Block_FB", 24 => "Block_FC", 28 => "Counter", 29 => "Timer",
        40 => "Bool", 48 => "LReal", 49 => "ULInt", 50 => "LInt", 51 => "LWord", 52 => "USInt", 53 => "UInt",
        54 => "UDInt", 55 => "SInt", 61 => "WChar", 62 => "WString", 64 => "LTime", 65 => "LTime_Of_Day",
        66 => "LDT", 67 => "DTL",
        _ => $"Softdatatype_{sd}",
    };

    /// <summary>Whether the identification of a session ("1;6ES7 211-1AE40-0XB0 ;V4.7") names an S7-1200.</summary>
    public static bool IsS71200(string? identification) =>
        identification?.Split(';') is { Length: > 1 } parts && parts[1].Trim() is { Length: > 6 } order && order.AsSpan(5, 2).SequenceEqual("21");

    /// <param name="bigEndian">All areas are big-endian (S7-1200); otherwise only the classic area is.</param>
    public static string Decode(byte[] blob, DbVariable v, bool bigEndian = false)
    {
        bool be = bigEndian || v.Area == 'C';
        int o = v.Offset;
        ushort U16(int p) => be ? BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(p)) : BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(p));
        uint U32(int p) => be ? BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(p)) : BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(p));
        ulong U64(int p) => be ? BinaryPrimitives.ReadUInt64BigEndian(blob.AsSpan(p)) : BinaryPrimitives.ReadUInt64LittleEndian(blob.AsSpan(p));
        var ci = CultureInfo.InvariantCulture;
        switch (v.Softdatatype)
        {
            // a BBool occupies a whole byte, its value is bit 0 (the bit number inherited from an enclosing
            // struct is not meaningful for it: G7_StepPlus_V6.X in a GRAPH instance DB read FALSE before)
            case BBool: return (blob[o] & 1) != 0 ? "TRUE" : "FALSE";
            case 1: return ((blob[o] >> v.Bit) & 1) != 0 ? "TRUE" : "FALSE";
            case 2: return $"16#{blob[o]:X2}";
            case 52: return blob[o].ToString(ci);
            case 55: return ((sbyte)blob[o]).ToString(ci);
            case 3: return "'" + Cp1252.GetString(blob, o, 1) + "'";
            case 4: return $"16#{U16(o):X4}";
            case 53: return U16(o).ToString(ci);
            case 5: return ((short)U16(o)).ToString(ci);
            case 61: return "WCHAR#'" + (char)U16(o) + "'";
            case 9: return "D#" + new DateTime(1990, 1, 1).AddDays(U16(o)).ToString("yyyy-MM-dd", ci);
            case 12: return "S5T#" + S5TimeMs(U16(o)) + "MS";
            case 6: return $"16#{U32(o):X8}";
            case 54: return U32(o).ToString(ci);
            case 7: return ((int)U32(o)).ToString(ci);
            case 11: return "T#" + ((int)U32(o)).ToString(ci) + "MS";
            case 10: return "TOD#" + TimeSpan.FromMilliseconds(U32(o)).ToString(@"hh\:mm\:ss\.fff", ci);
            case 8: return BitConverter.UInt32BitsToSingle(U32(o)).ToString("R", ci);
            case 48: return BitConverter.UInt64BitsToDouble(U64(o)).ToString("R", ci);
            case 49: return U64(o).ToString(ci);
            case 50: return ((long)U64(o)).ToString(ci);
            case 51: return $"16#{U64(o):X16}";
            case 64: return "LT#" + ((long)U64(o)).ToString(ci) + "NS";
            case 65:
            {
                ulong ns = U64(o);
                return "LTOD#" + TimeSpan.FromSeconds(ns / 1_000_000_000).ToString(@"hh\:mm\:ss", ci) + "." + (ns % 1_000_000_000).ToString("D9", ci);
            }
            case 66:
            {
                ulong ns = U64(o);   // nanoseconds since 1970-01-01
                return "LDT#" + DateTime.UnixEpoch.AddSeconds(ns / 1_000_000_000).ToString("yyyy-MM-dd-HH:mm:ss", ci) + "." + (ns % 1_000_000_000).ToString("D9", ci);
            }
            case 23 or 24 or 28 or 29: return U16(o).ToString(ci);
            case 19:
            {
                int max = blob[o], len = Math.Min(blob[o + 1], max);
                if (v.StrLen is uint sl && sl != max && sl != max + 2) throw new InvalidOperationException($"String length {max} does not match the type info ({sl})");
                return "'" + Cp1252.GetString(blob, o + 2, len) + "'";
            }
            case 62:
            {
                // Layout: [max count : 2][current count : 2][chars : 2 each] in the byte order of the area. The declared
                // length tells the order when the first word only fits it the other way round.
                bool wbe = be;
                if (v.StrLen is { } declared && U16(o) != declared &&
                    (be ? BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(o)) : BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(o))) == declared)
                    wbe = !be;
                ushort W16(int p) => wbe ? BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(p)) : BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(p));
                int max = W16(o), len = Math.Min(W16(o + 2), max);
                // Defensive: never read past the blob even if the stored counts are inconsistent.
                len = Math.Min(len, Math.Max(0, (blob.Length - (o + 4)) / 2));
                var chars = new char[len];
                for (int i = 0; i < len; i++) chars[i] = (char)W16(o + 4 + 2 * i);
                return "WSTRING#'" + new string(chars) + "'";
            }
            case Dtl:
            {
                int year = U16(o);
                byte mon = blob[o + 2], day = blob[o + 3], hh = blob[o + 5], mm = blob[o + 6], ss = blob[o + 7];
                uint ns = U32(o + 8);
                return $"DTL#{year:D4}-{mon:D2}-{day:D2}-{hh:D2}:{mm:D2}:{ss:D2}.{ns:D9}";
            }
            case 14:
            {
                int Bcd(byte x) => (x >> 4) * 10 + (x & 0x0F);
                int y = Bcd(blob[o]); y += y >= 90 ? 1900 : 2000;
                int ms = Bcd(blob[o + 6]) * 10 + (blob[o + 7] >> 4);
                return $"DT#{y:D4}-{Bcd(blob[o + 1]):D2}-{Bcd(blob[o + 2]):D2}-{Bcd(blob[o + 3]):D2}:{Bcd(blob[o + 4]):D2}:{Bcd(blob[o + 5]):D2}.{ms:D3}";
            }
            default:
            {
                int size = SizeOf(v.Softdatatype);
                if (size == 0) throw new NotSupportedException($"Data type {v.TypeName} not supported in the blob");
                return "16#" + Convert.ToHexString(blob, o, size);
            }
        }
    }

    private static long S5TimeMs(ushort raw)
    {
        int tb = (raw >> 12) & 0x03;
        int val = ((raw >> 8) & 0x0F) * 100 + ((raw >> 4) & 0x0F) * 10 + (raw & 0x0F);
        return val * (long)new[] { 10, 100, 1000, 10000 }[tb];
    }
}
