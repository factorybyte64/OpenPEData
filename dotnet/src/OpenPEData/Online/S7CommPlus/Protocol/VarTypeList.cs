using System.Collections.Generic;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// Offset information of a type-info member (VarTypeList element), little-endian on the wire.
/// </summary>
internal sealed class OffsetInfo
{
    public int Type;
    public uint OptAddress, NonOptAddress;
    public uint? StrLen;
    public int ArrayLowerBound;
    public uint ArrayElementCount;
    public int[] MdimLower = new int[6];
    public uint[] MdimCount = new uint[6];
    public uint? StructSizeNonOpt, StructSizeOpt;
    public uint RelationId;
    public bool HasRelation;
    public bool FbInstance, FbArray;
    public uint FbRetainOffset, FbVolatileOffset, FbClassicSize, FbRetainSize, FbVolatileSize;

    public int Dimensions
    {
        get { int n = 0; foreach (var c in MdimCount) if (c > 0) n++; return n; }
    }
    public bool Is1Dim => Type is 3 or 10 or 6 or 13 || (FbArray && Dimensions <= 1);
    public bool IsMDim => Type is 4 or 11 or 7 or 14 || (FbArray && Dimensions > 1);

    public static OffsetInfo Read(S7Reader r, int type)
    {
        var o = new OffsetInfo { Type = type };
        switch (type)
        {
            case 1: o.NonOptAddress = r.ReadUInt16LE(); o.OptAddress = r.ReadUInt16LE(); break;
            case 8: o.OptAddress = r.ReadUInt16LE(); o.NonOptAddress = r.ReadUInt16LE(); break;
            case 2 or 9:
                o.StrLen = r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE(); break;
            case 3 or 10:
                o.StrLen = r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.ArrayLowerBound = r.ReadInt32LE(); o.ArrayElementCount = r.ReadUInt32LE(); break;
            case 4 or 11:
                o.StrLen = r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.ArrayLowerBound = r.ReadInt32LE(); o.ArrayElementCount = r.ReadUInt32LE();
                ReadMdim(r, o); break;
            case 5 or 12:
                r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.RelationId = r.ReadUInt32LE(); o.HasRelation = true; Skip(r, 4); break;
            case 6 or 13:
                r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.ArrayLowerBound = r.ReadInt32LE(); o.ArrayElementCount = r.ReadUInt32LE();
                o.StructSizeNonOpt = r.ReadUInt32LE(); o.StructSizeOpt = r.ReadUInt32LE();
                o.RelationId = r.ReadUInt32LE(); o.HasRelation = true; Skip(r, 4); break;
            case 7 or 14:
                r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.ArrayLowerBound = r.ReadInt32LE(); o.ArrayElementCount = r.ReadUInt32LE();
                ReadMdim(r, o);
                o.StructSizeNonOpt = r.ReadUInt32LE(); o.StructSizeOpt = r.ReadUInt32LE();
                o.RelationId = r.ReadUInt32LE(); o.HasRelation = true; Skip(r, 4); break;
            case 15:
                r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.RelationId = r.ReadUInt32LE(); o.HasRelation = true; Skip(r, 4);
                o.FbInstance = true;
                o.FbRetainOffset = r.ReadUInt32LE(); o.FbVolatileOffset = r.ReadUInt32LE(); break;
            case 0:
                r.ReadUInt16LE(); r.ReadUInt16LE();
                o.OptAddress = r.ReadUInt32LE(); o.NonOptAddress = r.ReadUInt32LE();
                o.RelationId = r.ReadUInt32LE(); o.HasRelation = true; Skip(r, 4);
                o.FbArray = true;
                o.FbRetainOffset = r.ReadUInt32LE(); o.FbVolatileOffset = r.ReadUInt32LE();
                o.ArrayElementCount = r.ReadUInt32LE();
                o.FbClassicSize = r.ReadUInt32LE(); o.FbRetainSize = r.ReadUInt32LE(); o.FbVolatileSize = r.ReadUInt32LE();
                for (int i = 0; i < 6; i++) o.MdimLower[i] = r.ReadInt32LE();
                for (int i = 0; i < 6; i++) o.MdimCount[i] = r.ReadUInt32LE();
                o.ArrayLowerBound = o.MdimLower[0]; break;
        }
        return o;
    }

    private static void ReadMdim(S7Reader r, OffsetInfo o)
    {
        for (int i = 0; i < 6; i++) o.MdimLower[i] = r.ReadInt32LE();
        for (int i = 0; i < 6; i++) o.MdimCount[i] = r.ReadUInt32LE();
    }

    private static void Skip(S7Reader r, int u32s) { for (int i = 0; i < u32s; i++) r.ReadUInt32LE(); }
}

/// <summary>One member of a type info (VarTypeList element).</summary>
internal sealed class VarTypeElement
{
    public uint Lid, SymbolCrc;
    public byte Softdatatype;
    public ushort AttributeFlags;   // big-endian on the wire
    public byte BitOffsetInfo;
    public OffsetInfo Offset = new();
    public int OffsetInfoType => (AttributeFlags & 0xF000) >> 12;
}

internal static class VarLists
{
    /// <summary>VarTypeList: blocks of (u16 BE length, …); the first block starts with u32 LE first id.</summary>
    public static List<VarTypeElement> ReadTypeList(S7Reader r)
    {
        var list = new List<VarTypeElement>();
        int blockLen = r.ReadUInt16();
        int end = r.Pos + blockLen;
        r.ReadUInt32LE();                       // first id
        while (blockLen > 0)
        {
            while (r.Pos < end)
            {
                var e = new VarTypeElement
                {
                    Lid = r.ReadUInt32LE(),
                    SymbolCrc = r.ReadUInt32LE(),
                    Softdatatype = r.ReadByte(),
                    AttributeFlags = r.ReadUInt16(),
                    BitOffsetInfo = r.ReadByte(),
                };
                e.Offset = OffsetInfo.Read(r, e.OffsetInfoType);
                list.Add(e);
            }
            blockLen = r.ReadUInt16();
            end = r.Pos + blockLen;
        }
        return list;
    }

    /// <summary>VarNameList: blocks of (u16 BE length, [u8 len, UTF-8 name, u8 0]…).</summary>
    public static List<string> ReadNameList(S7Reader r)
    {
        var names = new List<string>();
        int blockLen = r.ReadUInt16();
        int end = r.Pos + blockLen;
        while (blockLen > 0)
        {
            while (r.Pos < end)
            {
                int n = r.ReadByte();
                names.Add(Encoding.UTF8.GetString(r.ReadBytes(n)));
                r.ReadByte();
            }
            blockLen = r.ReadUInt16();
            end = r.Pos + blockLen;
        }
        return names;
    }
}
