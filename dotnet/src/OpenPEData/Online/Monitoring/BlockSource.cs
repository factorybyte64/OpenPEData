using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Online.Monitoring;

/// <summary>Operand reference of a block (IntRefData, attribute 2583), with its monitor address if derivable.</summary>
internal sealed record BlockOperand(string RefId, string Name, string Scope, string TypeName, OperandAddress? Address,
    OperandSize Size, string? Constant)
{
    public bool IsBool => TypeName == "Bool";

    /// <summary>An array element with at least one index that is not a constant. Both formats: the project export
    /// names it <c>"DB".vb[*]</c> and nests an Expression ident; the CPU names it
    /// <c>"DB".vb["DB".x1]</c> and nests the index variable's own ident.</summary>
    public bool HasVariableIndex { get; init; }

    /// <summary>With exactly one nested index ident, and that one not a constant: the RefId of the index operand (a
    /// top-level ident in both formats); otherwise null.</summary>
    public string? VariableIndexRefId { get; init; }

    /// <summary>An array element (any index ident, constant or not). Without an address it may name several elements
    /// (the export calls <c>#sa[1]</c> and <c>#sa[3]</c> both <c>#sa[*]</c>), so its value is never computed.</summary>
    public bool IsElement { get; init; }
}

/// <summary>A code block read from the CPU with everything needed to monitor it.</summary>
internal sealed class BlockSource
{
    public required BlockInfo Info { get; init; }
    public required ulong CodeTimestamp { get; init; }        // attr 2453 (must match in the watch job)
    /// <summary>Attribute 2529; equals 2453 for LAD/FBD/SCL blocks, differs for GRAPH, where TIA uses it in the watch job.</summary>
    public ulong Timestamp2529 { get; init; }
    public required uint CodeSize { get; init; }              // attr 2451 (upper bound for code points)
    /// <summary>Network bodies in program order (NetPos), each the &lt;Network&gt; element.</summary>
    public required List<XElement> Networks { get; init; }
    public required Dictionary<string, BlockOperand> Operands { get; init; }
    public required XElement? IntRefData { get; init; }
    /// <summary>Interface member name → section (Input, Output, InOut, Static, Temp, Constant, Return).</summary>
    public Dictionary<string, string> Sections { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Block reference for watch jobs. The CPU checks attribute 2529: it equals 2453 for blocks compiled and
    /// downloaded together, but differs for GRAPH and after a block was reloaded on its own.
    /// </summary>
    public WatchBlockRef WatchRef => new(WatchBlockRef.TypeCode(Info.Type), Info.Number, Timestamp2529);

    /// <summary>
    /// Timestamp that identifies a block in a call condition: attribute 2529 (code) for OB/FC/FB,
    /// attribute 7733 for a DB.
    /// </summary>
    public static async Task<ulong> ReadTimestampAsync(S7CommPlusClient client, BlockInfo info, CancellationToken ct = default)
    {
        uint attr = info.Type == "DB" ? 7733u : 2529u;   // code blocks: 2529 (see WatchRef), falls back to 2453
        var (rv, objs) = await client.ExploreAsync(info.RelationId, new uint[] { attr, 2453 }, false, ct).ConfigureAwait(false);
        if (objs.Count > 0 && attr == 2529 && !objs[0].Attributes.ContainsKey(2529)) attr = 2453;
        if (objs.Count == 0 || !objs[0].Attributes.TryGetValue(attr, out var v))
            throw new System.IO.IOException($"Timestamp of {info.Type}{info.Number} not readable (0x{rv:X})");
        return Convert.ToUInt64(v.Scalar);
    }

    public static async Task<BlockSource> LoadAsync(S7CommPlusClient client, BlockInfo info, BlobDecompressor decomp,
        CancellationToken ct = default)
    {
        var (rv, objs) = await client.ExploreAsync(info.RelationId, Array.Empty<uint>(), false, ct).ConfigureAwait(false);
        if (objs.Count == 0) throw new System.IO.IOException($"Explore of {info.Type}{info.Number} failed (0x{rv:X})");
        var o = objs[0];
        ulong ts = o.Attributes.TryGetValue(2453, out var tsv) ? Convert.ToUInt64(tsv.Scalar) : 0;
        uint size = o.Attributes.TryGetValue(2451, out var sv) ? Convert.ToUInt32(sv.Scalar) : 0;
        ulong ts2529 = o.Attributes.TryGetValue(2529, out var t2) ? Convert.ToUInt64(t2.Scalar) : ts;

        var xml = new Dictionary<string, string>();
        foreach (var (id, v) in o.Attributes)
        {
            var blobs = new List<(string suffix, byte[] data)>();
            if (v.Scalar is byte[] b1) blobs.Add(("", b1));
            else if (v.Datatype == S7Datatype.Blob && v.Items is { } its)
                for (int i = 0; i < its.Count; i++)
                    if (its[i] is byte[] bi) blobs.Add(($"_{(v.SparseKeys is { } k ? k[i] : (uint)i)}", bi));
            foreach (var (suffix, data) in blobs)
                if (BlobDecompressor.DictId(data) is not null)
                    try { xml[$"{id}{suffix}"] = Encoding.UTF8.GetString(decomp.Decompress(data)); } catch { /* not xml */ }
        }

        return FromXml(info, ts, ts2529, size, xml);
    }

    /// <summary>
    /// Build the source from a folder with the block attributes as XML files (
    /// <c>2533_*_BodyDescription.xml</c>, <c>2583_*_IntRefData.xml</c>, <c>2544_InterfaceDescription.xml</c>).
    /// Offline, for the code point model and its verification; timestamps and code size are not known.
    /// </summary>
    public static BlockSource FromDirectory(string dir, string type, int number, string name = "")
    {
        var xml = new Dictionary<string, string>();
        foreach (var f in System.IO.Directory.GetFiles(dir, "*.xml"))
        {
            // 2533_3_BodyDescription.xml -> "2533_3", 2544_InterfaceDescription.xml -> "2544"
            var parts = System.IO.Path.GetFileNameWithoutExtension(f).Split('_');
            if (parts.Length < 2 || !uint.TryParse(parts[0], out _)) continue;
            string key = parts.Length > 2 && uint.TryParse(parts[1], out _) ? parts[0] + "_" + parts[1] : parts[0];
            xml[key] = System.IO.File.ReadAllText(f);
        }
        uint rel = type switch { "FB" => 0x8A120000u, "FC" => 0x8A130000u, "OB" => 0x8A320000u, _ => 0u } | (uint)number;
        return FromXml(new BlockInfo(type, number, name, rel, 0, null), 0, 0, 0, xml);
    }

    private static BlockSource FromXml(BlockInfo info, ulong ts, ulong ts2529, uint size, Dictionary<string, string> xml)
    {
        var nets = new List<XElement>();
        foreach (var (k, x) in xml.Where(kv => kv.Key.StartsWith("2533_") && kv.Value.Contains("<Network")))
            try { nets.Add(XElement.Parse(x)); } catch { /* skip */ }
        nets = nets.OrderBy(n => (int?)n.Attribute("NetPos") ?? 0).ToList();

        XElement? intRef = null;
        if (xml.FirstOrDefault(kv => kv.Key.StartsWith("2583")).Value is { } ir)
            try { intRef = XElement.Parse(ir); } catch { /* ignore */ }

        // interface sections; FB temps and in/outs are not part of the instance memory (registers / references)
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        if (xml.TryGetValue("2544", out var itf))
            try
            {
                foreach (var part in XElement.Parse(itf).Descendants().Where(e => e.Name.LocalName == "Part" &&
                             ((string?)e.Attribute("Kind") ?? "").EndsWith("Section", StringComparison.Ordinal)))
                {
                    string sec = ((string)part.Attribute("Kind")!)[..^"Section".Length];
                    var payload = part.Elements().FirstOrDefault(e => e.Name.LocalName == "Payload");
                    var top = payload?.Elements().FirstOrDefault(e => e.Name.LocalName == "Member");
                    foreach (var m in top?.Elements().Where(e => e.Name.LocalName == "Member" && e.Attribute("Name") is not null)
                                      ?? Enumerable.Empty<XElement>())
                        sections[(string)m.Attribute("Name")!] = sec;
                }
            }
            catch { /* interface not parseable: keep all */ }
        var notInInstance = new HashSet<string>(sections.Where(kv => kv.Value is "Temp" or "InOut").Select(kv => kv.Key),
                                                StringComparer.Ordinal);

        return new BlockSource
        {
            Info = info, CodeTimestamp = ts, Timestamp2529 = ts2529, CodeSize = size, Networks = nets,
            Operands = ParseOperands(intRef, info.Type == "FB", notInInstance), IntRefData = intRef,
            Sections = sections,
        };
    }

    private static string Decode(string xmlName)
    {
        // IntRefData names escape characters as _xHHHH_
        var sb = new StringBuilder();
        for (int i = 0; i < xmlName.Length; i++)
        {
            if (xmlName[i] == '_' && i + 6 < xmlName.Length && xmlName[i + 1] == 'x' && xmlName[i + 6] == '_' &&
                int.TryParse(xmlName.AsSpan(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out int c))
            { sb.Append((char)c); i += 6; }
            else sb.Append(xmlName[i]);
        }
        return sb.ToString();
    }

    /// <summary>Byte size of an elementary type (0 = not monitorable as one value).</summary>
    public static int TypeSize(string type) => type switch
    {
        "Bool" => 1,
        "Byte" or "SInt" or "USInt" or "Char" => 1,
        "Word" or "Int" or "UInt" or "Date" or "WChar" or "S5Time" => 2,
        // system types of one word: TIA's debug information reads them as 16 bit values at their AbsOffset
        "HW_ANY" or "CONN_OUC" => 2,
        "DWord" or "DInt" or "UDInt" or "Real" or "Time" or "Time_Of_Day" or "TOD" => 4,
        "LWord" or "LInt" or "ULInt" or "LReal" or "LTime" or "LTime_Of_Day" or "LTOD" or "Date_And_Time" or "DT" or "LDT" => 8,
        _ => 0,
    };

    /// <summary>
    /// Bit offset of an array element access, or null when the access has no array or the element's address is not
    /// known. Measured against the compiler's debug information:
    /// <list type="bullet">
    /// <item>LAD/FBD, global DB, constant index (a nested ident with a Constant access): AbsOffset is the element.</item>
    /// <item>An FB interface member (InterfaceAccess) or an SCL constant index (a nested Expression ident with a
    /// ConstantValue): AbsOffset is the start of the array. The element is start + (k - low) * stride; the stride is the element size for types of
    /// one byte or more. A Bool element (stride 8 bits in an optimized block, 1 bit in a standard one) is not
    /// computed: its address stays unknown.</item>
    /// <item>A variable index, several indices, a member below an element, or an unknown bound: not known.</item>
    /// </list>
    /// The offset is returned unchanged for an access without an array.
    /// </summary>
    internal static int? ElementOffset(XElement acc, string type, int off, IReadOnlyDictionary<string, int>? arrayStarts = null)
    {
        var arrays = acc.Elements().Where(e => e.Name.LocalName == "AccessObject" && (string?)e.Attribute("Type") == "Array").ToList();
        if (arrays.Count == 0)
        {
            // no array type on the access objects: a plain access, unless an access object nests an index ident (the
            // IntRefData of a project export carries no Type / TD; a CPU's does). Then only a global DB access with
            // constant indices is known (AbsOffset is the element); anything else, a variable index above all, has no
            // address
            var nested = acc.Elements().Where(e => e.Name.LocalName == "AccessObject").SelectMany(a => a.Elements().Where(e => e.Name.LocalName == "Ident")).ToList();
            if (nested.Count == 0) return off;
            bool allConstant = nested.All(i => i.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault()?.Name.LocalName == "Constant");
            return acc.Name.LocalName == "GlobalAccess" && allConstant ? off : null;
        }
        var allIdx = arrays.SelectMany(a => a.Elements().Where(e => e.Name.LocalName == "Ident")).ToList();
        // LAD/FBD, global DB, every index a Constant: AbsOffset is the final element (or member below it)
        if (acc.Name.LocalName == "GlobalAccess" && allIdx.Count > 0 && allIdx.All(i =>
                i.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault()?.Name.LocalName == "Constant"))
            return off;
        var objects = acc.Elements().Where(e => e.Name.LocalName == "AccessObject").ToList();
        if (arrays.Count != 1 || objects[^1] != arrays[0]) return null;
        // the start of the array: the whole array's own ident in the same IntRefData (the element idents of a nested
        // array carry the offset of the first member below the DB), else AbsOffset only when the
        // array is that first member itself (#na[k] of an FB interface, "DB".ab[k]); anything deeper is not known
        int? start = arrayStarts is not null && arrayStarts.TryGetValue(PathKey(acc), out int s0) ? s0
            : objects.IndexOf(arrays[0]) == (acc.Name.LocalName == "GlobalAccess" ? 1 : 0) ? off : null;
        if (start is null) return null;
        var ix = arrays[0].Elements().Where(e => e.Name.LocalName == "Ident").ToList();
        if (ix.Count != 1) return null;
        var ia = ix[0].Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
        if (ia is null) return null;
        string? k = ia.Name.LocalName switch
        {
            "Constant" => (string?)ia.Attribute("ValueString"),
            "Expression" => (string?)ia.Attribute("ConstantValue"),
            _ => null,
        };
        var bounds = System.Text.RegularExpressions.Regex.Match((string?)arrays[0].Attribute("TD") ?? "", @":Array\[(-?\d+)\.\.(-?\d+)\] of ");
        if (k is null || !int.TryParse(k, out int idx) || !bounds.Success) return null;
        int low = int.Parse(bounds.Groups[1].Value), high = int.Parse(bounds.Groups[2].Value);
        int size = TypeSize(type);
        if (idx < low || idx > high || type == "Bool" || size == 0) return null;
        return start.Value + (idx - low) * size * 8;
    }

    /// <summary>The access path without indices: access kind, DB number and the access object names.</summary>
    internal static string PathKey(XElement acc) =>
        acc.Name.LocalName + ":" + (string?)acc.Attribute("DbNumber") + ":" +
        string.Join(".", acc.Elements().Where(e => e.Name.LocalName == "AccessObject").Select(e => (string?)e.Attribute("Name")));

    public static Dictionary<string, BlockOperand> ParseOperands(XElement? root, bool isFb, ISet<string>? notInInstance = null)
    {
        var d = new Dictionary<string, BlockOperand>();
        if (root is null) return d;
        // whole arrays and their offsets, for the elements below them (ElementOffset)
        var arrayStarts = new Dictionary<string, int>();
        foreach (var a in root.Elements().Where(e => e.Name.LocalName == "Ident")
                     .Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "Access")?.Elements().FirstOrDefault()))
            if (a is not null && (string?)a.Attribute("Type") == "Array" && int.TryParse((string?)a.Attribute("AbsOffset"), out int ao) &&
                !a.Descendants().Any(x => x.Name.LocalName == "Ident"))
                arrayStarts.TryAdd(PathKey(a), ao);
        foreach (var id in root.Elements().Where(e => e.Name.LocalName == "Ident"))
        {
            string refId = (string?)id.Attribute("RefId") ?? "";
            string name = Decode((string?)id.Attribute("Name") ?? "");
            string scope = (string?)id.Attribute("Scope") ?? "";
            var acc = id.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
            if (acc is null) continue;
            string type = (string?)acc.Attribute("Type") ?? "";
            int.TryParse((string?)acc.Attribute("AbsOffset"), out int off);
            int bytes = TypeSize(type);
            if (ElementOffset(acc, type, off, arrayStarts) is { } eo) off = eo;
            else if (name.Contains('[')) bytes = 0;   // an element whose address is not known: no monitor address (fail closed)
            var size = type == "Bool" ? OperandSize.Bool : OperandSize.OfBytes(Math.Max(bytes, 1));
            OperandAddress? addr = null;
            string? constant = null;
            switch (acc.Name.LocalName)
            {
                case "SimpleAccess" when bytes > 0:
                    addr = ((string?)acc.Attribute("Range")) switch
                    {
                        "Memory" => OperandAddress.Memory(off, type == "Bool"),
                        "Input" => OperandAddress.Input(off, type == "Bool"),
                        "Output" => OperandAddress.Output(off, type == "Bool"),
                        _ => null,
                    };
                    break;
                case "GlobalAccess" when bytes > 0 && int.TryParse((string?)acc.Attribute("DbNumber"), out int db):
                    addr = OperandAddress.Db(db, off);
                    break;
                case "InterfaceAccess" when isFb && bytes > 0:
                {
                    // FB in/out/static live in the instance; temps and in/outs do not
                    string? first = acc.Elements().FirstOrDefault(e => e.Name.LocalName == "AccessObject")?.Attribute("Name")?.Value;
                    if (first is null || notInInstance is null || !notInInstance.Contains(first))
                        addr = OperandAddress.Instance(off);
                    break;
                }
                case "Constant":
                    constant = (string?)acc.Attribute("ValueString");
                    break;
            }
            if (name.StartsWith('#') == false && scope == "Local") name = "#" + name.TrimStart('#');
            // index idents nested in the access objects: a Constant (LAD/FBD) or an Expression with a ConstantValue
            // (SCL) is a constant index; anything else (export: an Expression ident, CPU: the index variable's ident)
            // is a variable one
            var idx = acc.Elements().Where(e => e.Name.LocalName == "AccessObject")
                .SelectMany(a => a.Descendants().Where(e => e.Name.LocalName == "Ident")).ToList();
            static bool IsConstantIndex(XElement i) =>
                i.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault() is { } a &&
                (a.Name.LocalName == "Constant" || a.Name.LocalName == "Expression" && a.Attribute("ConstantValue") is not null);
            bool variable = idx.Any(i => !IsConstantIndex(i));
            d[refId] = new BlockOperand(refId, name, scope, type, addr, size, constant)
            {
                HasVariableIndex = variable,
                IsElement = idx.Count > 0,
                VariableIndexRefId = variable && idx.Count == 1 ? (string?)idx[0].Attribute("RefId") : null,
            };
        }
        return d;
    }
}
