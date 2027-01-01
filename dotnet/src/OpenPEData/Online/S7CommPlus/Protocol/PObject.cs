using System;
using System.Collections.Generic;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// A decoded S7CommPlus object: its ids, attributes (with the raw value bytes so a value can be
/// echoed back verbatim, e.g. the ServerSessionVersion for session setup), relations and children.
/// </summary>
internal sealed class PObject
{
    private const byte StartOfObject = 0xA1, TerminatingObject = 0xA2, Attribute = 0xA3,
        Relation = 0xA4, Association = 0xA9, VartypeList = 0xAB, VarnameList = 0xAC, StartOfTagDescription = 0xAA;

    public uint RelationId;
    public uint ClassId;
    public uint ClassFlags;
    public uint AttributeId;
    public readonly Dictionary<uint, PValue> Attributes = new();
    public readonly Dictionary<uint, byte[]> AttributeRaw = new(); // id -> raw value bytes
    public readonly Dictionary<uint, uint> Relations = new();
    public readonly List<PObject> Children = new();
    public List<VarTypeElement>? VarTypes;   // type info members (0xAB)
    public List<string>? VarNames;           // type info member names (0xAC)

    /// <summary>The decoding stopped at an element that is not known: attributes or children are missing.</summary>
    public bool Incomplete;

    public static PObject Decode(S7Reader r)
    {
        PObject? obj = null;
        bool terminate = false;
        while (!terminate && r.Remaining > 0)
        {
            byte tag = r.ReadByte();
            switch (tag)
            {
                case StartOfObject:
                    if (obj == null)
                    {
                        obj = ReadHeader(r);
                        DecodeInner(r, obj);
                        terminate = true;
                    }
                    else
                    {
                        var child = ReadHeader(r);
                        DecodeInner(r, child);
                        obj.Children.Add(child);
                    }
                    break;
                case TerminatingObject:
                    terminate = true;
                    break;
                case Attribute:
                {
                    obj ??= new PObject();
                    uint id = r.ReadVlqU32();
                    int start = r.Pos;
                    PValue val = PValue.Deserialize(r);
                    obj.AttributeRaw[id] = r.Slice(start, r.Pos);
                    obj.Attributes[id] = val;
                    break;
                }
                case Relation:
                {
                    obj ??= new PObject();
                    uint relId = r.ReadVlqU32();
                    uint val = r.ReadUInt32();
                    obj.Relations[relId] = val;
                    break;
                }
                case Association:
                    SkipAssociation(r);
                    break;
                case StartOfTagDescription:
                    break; // legacy 1200, skip
                case VartypeList:
                    obj ??= new PObject();
                    obj.VarTypes = VarLists.ReadTypeList(r);
                    break;
                case VarnameList:
                    obj ??= new PObject();
                    obj.VarNames = VarLists.ReadNameList(r);
                    break;
                default:
                    (obj ??= new PObject()).Incomplete = true;
                    terminate = true;
                    r.Pos -= 1;
                    break;
            }
        }
        return obj ?? new PObject();
    }

    /// <summary>Association of a communication processor with a target: id, number (32-bit), target.</summary>
    private static void SkipAssociation(S7Reader r)
    {
        r.ReadVlqU32();
        r.ReadUInt32();
        r.ReadVlqU32();
    }

    private static PObject ReadHeader(S7Reader r)
    {
        var o = new PObject { RelationId = r.ReadUInt32(), ClassId = r.ReadVlqU32(), ClassFlags = r.ReadVlqU32(), AttributeId = r.ReadVlqU32() };
        if (o.AttributeId != 0) r.ReadVlqU32();   // attribute id flags follow a non-zero attribute id
        return o;
    }

    // Children/attributes of an already-started object share the same loop (minus the header).
    private static void DecodeInner(S7Reader r, PObject obj)
    {
        bool terminate = false;
        while (!terminate && r.Remaining > 0)
        {
            byte tag = r.ReadByte();
            switch (tag)
            {
                case StartOfObject:
                {
                    var child = ReadHeader(r);
                    DecodeInner(r, child);
                    obj.Children.Add(child);
                    break;
                }
                case TerminatingObject:
                    terminate = true;
                    break;
                case Attribute:
                {
                    uint id = r.ReadVlqU32();
                    int start = r.Pos;
                    PValue val = PValue.Deserialize(r);
                    obj.AttributeRaw[id] = r.Slice(start, r.Pos);
                    obj.Attributes[id] = val;
                    break;
                }
                case Relation:
                {
                    uint relId = r.ReadVlqU32();
                    uint val = r.ReadUInt32();
                    obj.Relations[relId] = val;
                    break;
                }
                case Association:
                    SkipAssociation(r);
                    break;
                case StartOfTagDescription:
                    break;
                case VartypeList:
                    obj.VarTypes = VarLists.ReadTypeList(r);
                    break;
                case VarnameList:
                    obj.VarNames = VarLists.ReadNameList(r);
                    break;
                default:
                    obj.Incomplete = true;
                    terminate = true;
                    r.Pos -= 1;
                    break;
            }
        }
    }
}
