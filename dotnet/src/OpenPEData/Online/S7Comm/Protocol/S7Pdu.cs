using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace OpenPEData.Online.S7Comm.Protocol;

/// <summary>PDU types (ROSCTR) of S7comm.</summary>
internal enum S7PduType : byte
{
    Job = 1,
    Ack = 2,
    AckData = 3,
    UserData = 7,
}

/// <summary>One S7comm PDU: header, parameter and data part. Ack and AckData carry an error class and code.</summary>
internal sealed class S7Pdu
{
    public const byte ProtocolId = 0x32;

    public S7PduType Type { get; init; }
    public ushort Reference { get; init; }
    public byte[] Parameter { get; init; } = [];
    public byte[] Data { get; init; } = [];
    public byte ErrorClass { get; init; }
    public byte ErrorCode { get; init; }

    public int HeaderLength => Type is S7PduType.Ack or S7PduType.AckData ? 12 : 10;

    public byte[] Encode()
    {
        var b = new byte[HeaderLength + Parameter.Length + Data.Length];
        b[0] = ProtocolId;
        b[1] = (byte)Type;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), Reference);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), (ushort)Parameter.Length);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), (ushort)Data.Length);
        if (HeaderLength == 12)
        {
            b[10] = ErrorClass;
            b[11] = ErrorCode;
        }
        Parameter.CopyTo(b, HeaderLength);
        Data.CopyTo(b, HeaderLength + Parameter.Length);
        return b;
    }

    public static S7Pdu Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length < 10 || b[0] != ProtocolId)
            throw new InvalidDataException("S7comm: not an S7 PDU");
        var type = (S7PduType)b[1];
        int head = type is S7PduType.Ack or S7PduType.AckData ? 12 : 10;
        if (b.Length < head) throw new InvalidDataException("S7comm: PDU too short");
        int pl = BinaryPrimitives.ReadUInt16BigEndian(b[6..]);
        int dl = BinaryPrimitives.ReadUInt16BigEndian(b[8..]);
        if (head + pl + dl > b.Length) throw new InvalidDataException("S7comm: PDU length does not match");
        return new S7Pdu
        {
            Type = type,
            Reference = BinaryPrimitives.ReadUInt16BigEndian(b[4..]),
            ErrorClass = head == 12 ? b[10] : (byte)0,
            ErrorCode = head == 12 ? b[11] : (byte)0,
            Parameter = b.Slice(head, pl).ToArray(),
            Data = b.Slice(head + pl, dl).ToArray(),
        };
    }

    /// <summary>Text of a header error (error class and code of Ack/AckData).</summary>
    public static string HeaderErrorText(byte errorClass, byte errorCode)
    {
        int code = errorClass << 8 | errorCode;
        return code switch
        {
            0x8104 => "service not supported or not allowed in this state",
            0x8500 => "PDU too long or wrong length",
            0xD209 => "object not found",
            0xD241 => "password required",
            0xD401 => "information function not available",
            0xD602 => "wrong password",
            0xD604 or 0xD605 => "no password set",
            _ => ErrorClassText(errorClass),
        };
    }

    static string ErrorClassText(byte errorClass) => errorClass switch
    {
        0x81 => "error in the application relation",
        0x82 => "error in object definition",
        0x83 => "no resources available",
        0x84 => "error in service processing",
        0x85 => "error in supplies",
        0x87 => "access error",
        0xD2 => "error in block function",
        0xD4 => "error in diagnostic function",
        0xD6 => "protection error",
        0xD8 => "error in upload/download",
        _ => "error",
    };

    /// <summary>Text of an item return code (Read Var data item, UserData data part).</summary>
    public static string ReturnCodeText(byte code) => code switch
    {
        0x01 => "hardware fault",
        0x03 => "access to the object not allowed",
        0x05 => "address out of range",
        0x06 => "data type not supported",
        0x07 => "data type inconsistent",
        0x0A => "object does not exist",
        0xFF => "success",
        _ => "error 0x" + code.ToString("X2"),
    };
}

/// <summary>UserData parameter (functions of the CPU besides read/write: SZL, blocks, clock, security).</summary>
internal sealed class S7UserData
{
    public const byte GroupProgrammer = 1;
    public const byte GroupCyclic = 2;
    public const byte GroupBlocks = 3;
    public const byte GroupSzl = 4;
    public const byte GroupSecurity = 5;
    public const byte GroupTime = 7;

    public byte Group { get; init; }
    public byte Subfunction { get; init; }
    public byte Sequence { get; init; }
    public bool IsResponse { get; init; }
    public bool LastUnit { get; init; } = true;
    public ushort ErrorCode { get; init; }
    public byte ReturnCode { get; init; } = 0xFF;
    public byte[] Payload { get; init; } = [];

    /// <summary>Parameter and data of a request; a follow-up request (sequence != 0) asks for the next part.</summary>
    public static (byte[] Param, byte[] Data) Request(byte group, byte subfunction, ReadOnlySpan<byte> payload, byte sequence = 0)
    {
        if (sequence != 0)
        {
            byte[] p = [0x00, 0x01, 0x12, 0x08, 0x12, (byte)(0x40 | group), subfunction, sequence, 0, 0, 0, 0];
            return (p, [0x0A, 0x00, 0x00, 0x00]);
        }
        byte[] param = [0x00, 0x01, 0x12, 0x04, 0x11, (byte)(0x40 | group), subfunction, 0x00];
        var data = new byte[4 + payload.Length];
        data[0] = 0xFF;
        data[1] = payload.Length == 0 ? (byte)0x00 : (byte)0x09;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)payload.Length);
        payload.CopyTo(data.AsSpan(4));
        if (payload.Length == 0) data[0] = 0x0A;
        return (param, data);
    }

    public static S7UserData Parse(S7Pdu pdu)
    {
        var p = pdu.Parameter;
        if (pdu.Type != S7PduType.UserData || p.Length < 8 || p[2] != 0x12)
            throw new InvalidDataException("S7comm: not a UserData response");
        bool response = (p[5] & 0xF0) == 0x80;
        bool last = true;
        ushort error = 0;
        if (p[3] >= 8 && p.Length >= 12)
        {
            last = p[9] == 0;
            error = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(10));
        }
        var d = pdu.Data;
        byte rc = d.Length > 0 ? d[0] : (byte)0x0A;
        byte[] payload = [];
        if (d.Length >= 4)
        {
            int len = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(2));
            payload = d.AsSpan(4, Math.Min(len, d.Length - 4)).ToArray();
        }
        return new S7UserData
        {
            Group = (byte)(p[5] & 0x0F),
            Subfunction = p[6],
            Sequence = p[7],
            IsResponse = response,
            LastUnit = last,
            ErrorCode = error,
            ReturnCode = rc,
            Payload = payload,
        };
    }
}

/// <summary>Helpers for the BCD date/time format of S7-300/400 (DATE_AND_TIME, diagnostic buffer, clock).</summary>
internal static class S7Bcd
{
    public static int FromBcd(byte b) => (b >> 4) * 10 + (b & 0x0F);

    public static byte ToBcd(int v) => (byte)((v / 10 % 10) << 4 | v % 10);

    /// <summary>DATE_AND_TIME (8 bytes): year, month, day, hour, minute, second, ms (3 digits) and weekday.
    /// Null when the bytes do not form a valid date.</summary>
    public static DateTime? DateAndTime(ReadOnlySpan<byte> b)
    {
        if (b.Length < 8) return null;
        int y = FromBcd(b[0]);
        y += y >= 90 ? 1900 : 2000;
        int mo = FromBcd(b[1]), d = FromBcd(b[2]), h = FromBcd(b[3]), mi = FromBcd(b[4]), s = FromBcd(b[5]);
        int ms = FromBcd(b[6]) * 10 + (b[7] >> 4);
        if (mo is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo) || h > 23 || mi > 59 || s > 59 || ms > 999)
            return null;
        return new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Unspecified);
    }
}

/// <summary>Reads big-endian values from a payload.</summary>
internal static class S7Read
{
    public static ushort U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b[o..]);

    public static uint U32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt32BigEndian(b[o..]);

    public static string Text(ReadOnlySpan<byte> b, int o, int n)
    {
        var s = b.Slice(o, Math.Min(n, Math.Max(0, b.Length - o)));
        int end = s.IndexOf((byte)0);
        if (end >= 0) s = s[..end];
        return System.Text.Encoding.Latin1.GetString(s).Trim();
    }

    public static IEnumerable<int> Range(int count) { for (int i = 0; i < count; i++) yield return i; }
}
