using System.Text;
using System.Text.RegularExpressions;
using OpenPEData.Online.S7CommPlus.Diagnostics;

namespace OpenPEData.Tests.Online;

/// <summary>Decoders of the online diagnostics: buffer records, text library, alarms, identification, PROFINET.</summary>
public static class OnlineDiagnosticsTests
{
    const string Rec400E = "2001000F18EC9CE738EDD5A8400E0C0100664000100000340002000006080000";
    const string Rec4427Summary = "3401005F18ECA1BC1438220044270C0000008105108000320002000000140001F00900B600000000C0A8000A0000000000000000";
    const string Rec4427 = "3401005F18ECA1AF0A23903844270C0000008105000000320002000000000000F00900B600000000C0A8000A0000000000000000";
    const string Rec418A = "2001000F18EC9CCC3AB52F40418A0C67000000000000003200020000560A0002";
    const string Rec3955 = "2001000318EC9CCC0A84F1283955000000000000000001010002000000000000";
    const string Rec3955Going = "2000000318EC3B9B3F06A8303955000038550000000001010002000000000000";
    const string Rec4001 = "2001000F18EC9CCB85A63B9040010C010301000010000034000200000F030000";
    const string Rec401A = "3401001318EC9CC0A4B62D18401A00000FFF0000100200000002000000000000F0000001000000000000071B0234BCEC625CF0B0";

    static DiagBufferEntry Entry(string hex) => DiagBufferEntry.Decode(1, Convert.FromHexString(hex))!;

    [Test]
    public static void BufferRecords()
    {
        var c = new Check("diag records");
        var e = Entry(Rec400E);
        c.Eq(0x400E, (int)e.EventId, "event id");
        c.True(e.Incoming, "incoming");
        c.Eq(0x0F, (int)e.EventClass, "event class");
        c.Eq(0x34, (int)e.SourceObject, "source object");
        c.Eq(0x1000, (int)e.InfoFlags, "info flags");
        c.True(e.TimestampUtc.AddTicks(-(e.TimestampUtc.Ticks % 10_000)) == new DateTime(2026, 11, 29, 20, 7, 48, 320, DateTimeKind.Utc), "timestamp");
        c.True(Entry(Rec3955).Incoming, "hardware event incoming");
        c.Eq("Error", Entry(Rec3955).ClassText, "class text");
        c.True(!Entry(Rec3955Going).Incoming, "hardware event outgoing");
        c.Eq(0x0101, (int)Entry(Rec3955Going).SourceObject, "source of the outgoing event");
        var d = Entry(Rec4427Summary).Details().ToList();
        c.True(d.Contains("SessionID 0-33029"), "session id");
        c.True(d.Contains("Summary message for 1 occurrences during the last 20 second(s)"), "summary");
        c.True(d.Contains("Client IP 192.168.0.10"), "client address");
        c.True(Entry(Rec400E).Details().Contains("CPU changes from STARTUP to RUN mode"), "mode change");
        c.Done();
    }

    static CpuTextLibrary Library()
    {
        var lists = new Dictionary<int, Dictionary<int, string>>
        {
            [0x0002] = new()
            {
                [0x0000] = "",
                [0x0003] = "STOP (initialization)",
                [0x0006] = "STARTUP",
                [0x0008] = "RUN",
                [0x000F] = "OFF",
                [0x0040] = " - No startup inhibit set \n",
                [0x0066] = "WARM RESTART",
                [0x0301] = "Program card (external load memory)",
                [0x0C67] = "MC Base",
                [0x1000] = "CPU changes from @17Y%t#7W@ to @18Y%t#7W@ mode \n",
                [0x1002] = "CPU changes to DEFECTIVE mode (system reaction) \n",
                [0x1080] = "Summary message for @17Y%t#7W@@10W%u@ occurrences during the last @18Y%u@ second(s) \n",
                [0x3955] = "Hardware component not available due to type mismatch \n",
                [0x4001] = "Boot up \n@4W%t#7W@ \nmemory card type: @3W%t#7W@ \n",
                [0x400E] = "Communication initiated request: @3W%t#7W@ \nPending startup inhibit(s): \n@7Y%t#7W@@8Y%t#7W@ \n",
                [0x401A] = "Serious firmware exception \n(internal system code: @2X%8X@ @3X%8X@ @5X%8X@) \n",
                [0x418A] = "Technology package @2W%t#7W@ loaded: Version: @17Y%s@@18Y%u@.@19Y%u@.@20Y%u@",
                [0x4427] = "System initiated session termination\n SessionID @3W%u@-@4W%u@\n",
            },
            [0x00FF] = new()
            {
                [0x0003] = "Error: @1W%t#7W@ @5W%t#7W@ \n HW_ID= @6W%5u@",
                [0x000F] = "CPU info: @1W%t#7W@ @5W%t#7W@ \n HW_ID= @6W%5u@",
                [0x0013] = "Temporary CPU error: @1W%t#7W@ @5W%t#7W@ \n HW_ID= @6W%5u@",
                [0x005F] = "Security information: @1W%t#7W@ @5W%t#7W@ \n HW_ID= @6W%5u@",
            },
            [0x8002] = new()
            {
                [0x3955] = "A hardware component was inserted but its type does not match the configured module type.",
            },
        };
        var pool = new MemoryStream();
        pool.Write([2, 0, 0, 0, 0, 0, 0, 0]);
        var index = new MemoryStream();
        var dir = new MemoryStream();
        dir.Write(new byte[20]);
        foreach (var (listId, texts) in lists)
        {
            dir.Write(BitConverter.GetBytes((ushort)listId));
            dir.Write(BitConverter.GetBytes((uint)index.Length));
            index.Write(BitConverter.GetBytes((uint)texts.Count));
            foreach (var (id, text) in texts)
            {
                index.Write(BitConverter.GetBytes((ushort)id));
                index.Write(BitConverter.GetBytes((uint)pool.Length));
                var b = Encoding.UTF8.GetBytes(text);
                pool.Write(BitConverter.GetBytes((ushort)b.Length));
                pool.Write(b);
            }
        }
        return CpuTextLibrary.Parse(0x0409, dir.ToArray(), index.ToArray(), pool.ToArray());
    }

    static string Norm(string? s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

    [Test]
    public static void TextLibraryAndFormatter()
    {
        var c = new Check("diag texts");
        var lib = Library();
        c.Eq("WARM RESTART", lib.Get(0x0002, 0x0066), "text");
        c.True(lib.Get(0x0002, 0x7777) is null, "missing text");
        c.Eq(3, lib.Lists.Count, "lists");
        var f = new DiagTextFormatter(lib);
        foreach (var (record, expected) in new[]
        {
            (Rec400E, "CPU info: Communication initiated request: WARM RESTART Pending startup inhibit(s): - No startup inhibit set CPU changes from STARTUP to RUN mode"),
            (Rec4427, "Security information: System initiated session termination SessionID 0-33029"),
            (Rec4427Summary, "Security information: System initiated session termination SessionID 0-33029 Summary message for 1 occurrences during the last 20 second(s)"),
            (Rec418A, "CPU info: Technology package MC Base loaded: Version: V10.0.2"),
            (Rec3955, "Error: Hardware component not available due to type mismatch"),
            (Rec4001, "CPU info: Boot up memory card type: Program card (external load memory) CPU changes from OFF to STOP (initialization) mode"),
            (Rec401A, "Temporary CPU error: Serious firmware exception (internal system code: 16#0FFF0000 16#10020000 16#00000000) CPU changes to DEFECTIVE mode (system reaction)"),
        })
            c.Eq(expected, Norm(f.Format(Entry(record))), "text of " + record[24..28]);
        c.True((f.Help(Entry(Rec3955)) ?? "").StartsWith("A hardware component was inserted", StringComparison.Ordinal), "help text");
        c.Done();
    }

    [Test]
    public static void AlarmsIdentificationProfinet()
    {
        var c = new Check("diag data");
        var a = new ActiveAlarm();
        foreach (var v in new[] { "01020001", "0002", "006C", "00", "00" })
            a.AssociatedValues.Add(Convert.FromHexString(v));
        a.Texts[(0x0409, 2)] = "Error : GRAPH-Interlock : PLC_1 : Sequence : Step2 : S@1%03d@ : ";
        c.Eq("Error : GRAPH-Interlock : PLC_1 : Sequence : Step2 : S002 : ", a.FormattedText(2), "associated value");
        a = new ActiveAlarm();
        a.AssociatedValues.Add(Convert.FromHexString("010100"));
        a.AssociatedValues.Add(Convert.FromHexString("3955000000000000000001010002000000000000"));
        c.Eq(0x3955, (int)a.EventId!, "event id of a system alarm");

        var id = ModuleIdent.Parse(Convert.FromHexString(
            "002000380100002A36455337203531322D31444D30332D30414230205320432D4131423243334434303030300003560401000000000000000101000E"));
        c.True(id is not null, "identification");
        c.Eq("6ES7 512-1DM03-0AB0", id!.OrderNumber, "order number");
        c.Eq("S C-A1B2C3D40000", id.SerialNumber, "serial number");
        c.Eq("V4.1.0", id.Firmware, "firmware");
        c.Eq(3, (int)id.Hardware, "hardware version");

        var pn = PnInterfaceInfo.Parse(Convert.FromHexString(
            "040000840100000000000000000180000212002C010200010232002401000000000102030405060708090A0B0C0D0E0F000000010B6D7270646F6D61696E2D31" +
            "0240002401000B706C6373746174696F6E3100000200000000010000C0A80001FFFFFF00C0A800010251001C01010000008C05350158061F0000000000000000" +
            "000000000000000004000058010000000000000000018001020F0028010000000001800108706F72742D30303100000000000000000000000000000000020000" +
            "000000010251001C0101000000000000000000000000000000000000000000000000000004000058010000000000000000018002020F00280100000000018002" +
            "08706F72742D30303200000000000000000000000000000000020000000000010251001C01010000000000000000000000000000000000000000000000000000" +
            "04000080010000000000000000018003020F0050010000000001800308706F72742D30303301000008706F72742D3030310F706C6373746174696F6E322E706E" +
            "3100000080000001020000000002000000100000000000000000000005010000000000010251001C0101000000CA07C00158061F000000000000000000000000" +
            "00000000"));
        c.Eq("plcstation1", pn.StationName, "station name");
        c.Eq("02-00-00-00-00-01", pn.Mac, "MAC address");
        c.Eq("192.168.0.1", pn.Ip, "IP address");
        c.Eq(3, pn.Ports.Count, "ports");
        c.True(!pn.Ports[0].LinkUp, "port 1 down");
        var p3 = pn.Ports[2];
        c.Eq("port-003", p3.Name, "port name");
        c.True(p3.LinkUp, "port 3 up");
        c.Eq("TP 100 Mbps full duplex", p3.MauText, "medium");
        c.Eq("plcstation2.pn1 / port-001 (02-00-00-00-00-02)", string.Join("|", p3.Peers), "neighbour");

        c.Eq("green on", CpuDiagInfo.LedText(2, "green", "yellow"), "LED 2");
        c.Eq("yellow on", CpuDiagInfo.LedText(3, "green", "yellow"), "LED 3");
        c.Eq("green/yellow flashing", CpuDiagInfo.LedText(6, "green", "yellow"), "LED 6");
        c.Eq("off", CpuDiagInfo.LedText(1, "green", "yellow"), "LED 1");
        c.Done();
    }
}
