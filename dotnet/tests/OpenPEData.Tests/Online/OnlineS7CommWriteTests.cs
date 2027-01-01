using OpenPEData.Online;
using OpenPEData.Online.S7Comm;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Tests.Online;

/// <summary>S7comm writing: the write guard, values, clock, operating state and download against PDUs recorded from
/// S7-PLCSIM V5.4 (test program samples/step7/stl300), and the value encoder without a CPU.</summary>
public static class OnlineS7CommWriteTests
{
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", "S7Comm", "plcsim300-write.txt");

    /// <summary>FC1 of the test program with the number 99, in the load memory format.</summary>
    const string Fc99 =
        "70700101010C00630000009E0000000003DB00C63D4D03D996453D4D0012000A0004003AFBC20002681EFBC20004681E600A7E6700007E630000" +
        "380300007FFF3920FB920008FFF800077E630000FBC60006650130037FFFFBC6000665000100000A00000005010501050601020705000200120026" +
        "000100110000000000000000000000000000000000000000000000000001003B530000000000000000";

    static T? Throws<T>(Check c, Func<Task> a, string what) where T : Exception
    {
        try
        {
            a().GetAwaiter().GetResult();
            c.Fail(what + ": no " + typeof(T).Name);
        }
        catch (T e)
        {
            c.True(true, what);
            return e;
        }
        return null;
    }

    [Test]
    public static void Guard()
    {
        var c = new Check("S7comm write guard: permissions, fail-safe and H CPUs, audit");
        var audit = new List<S7CommAuditEntry>();
        using var plc = S7CommConnection.ConnectAsync(new ReplayChannel(Fixture), "plcsim", 0, 2,
            options: new S7CommOptions { Audit = audit.Add }).GetAwaiter().GetResult();
        var e = Throws<PlcOperationNotAllowedException>(c,
            () => plc.WriteValuesAsync(new Dictionary<string, string> { ["MW10"] = "1" }), "write without AllowWrite");
        c.True(e?.Message.Contains("AllowWrite", StringComparison.Ordinal) == true, "message names the option");
        Throws<PlcOperationNotAllowedException>(c, () => plc.SetOperatingStateAsync(S7CommStateRequest.Stop), "stop without AllowStateChange");
        Throws<PlcOperationNotAllowedException>(c, () => plc.SetClockAsync(DateTime.Now), "clock without AllowStateChange");
        Throws<PlcOperationNotAllowedException>(c, () => plc.DownloadBlockAsync(Convert.FromHexString(Fc99)), "download without AllowDownload");
        Throws<PlcOperationNotAllowedException>(c, () => plc.DeleteBlockAsync("FC", 99), "delete without AllowDownload");
        Throws<PlcOperationNotAllowedException>(c, () => plc.CompressMemoryAsync(), "compress without AllowDownload");
        c.Eq(6, audit.Count, "every refusal is audited");
        c.True(audit.All(a => !a.Succeeded && a.Cpu == "6ES7 841-0CC05-0YA5"), "audit entries: refused, with the CPU");

        using var io = S7CommConnection.ConnectAsync(new ReplayChannel(Fixture), "plcsim", 0, 2,
            options: new S7CommOptions { AllowWrite = true }).GetAwaiter().GetResult();
        Throws<PlcOperationNotAllowedException>(c,
            () => io.WriteValuesAsync(new Dictionary<string, string> { ["IB0"] = "1" }), "inputs need AllowInputAndPeripheryWrite");
        Throws<PlcOperationNotAllowedException>(c,
            () => io.WriteValuesAsync(new Dictionary<string, string> { ["PAW256"] = "1" }), "peripheral outputs too");

        c.True(S7CommConnection.IsFailSafeOrder("6ES7 315-2FJ14-0AB0"), "315F-2 PN/DP is fail-safe");
        c.True(S7CommConnection.IsFailSafeOrder("6ES7 151-7FA21-0AB0"), "IM 151-7 F-CPU is fail-safe");
        c.True(!S7CommConnection.IsFailSafeOrder("6ES7 315-2EH14-0AB0"), "315-2 PN/DP is not fail-safe");
        foreach (var order in new[] { "6ES7 214-1AF40-0XB0", "6ES7 212-1HF50-0XB0", "6AG1 214-1AF40-5XB0", "6ES7 511-1FL03-0AB0", "6ES7 512-1SM03-0AB0", "6ES7 515-2UN03-0AB0" })
            c.True(S7CommConnection.IsFailSafeOrder(order), order + " is fail-safe");
        foreach (var order in new[] { "6ES7 214-1AG40-0XB0", "6ES7 511-1AL03-0AB0", "6ES7 512-1DM03-0AB0" })
            c.True(!S7CommConnection.IsFailSafeOrder(order), order + " is not fail-safe");
        c.True(S7CommConnection.IsHighAvailabilityOrder("6ES7 414-4HM14-0AB0"), "414-4H is an H CPU");
        c.True(!S7CommConnection.IsHighAvailabilityOrder("6ES7 841-0CC05-0YA5"), "PLCSIM is not an H CPU");
        c.Done();
    }

    [Test]
    public static void Session()
    {
        var c = new Check("S7comm writing against PLCSIM: values, clock, STOP/RUN, download, delete, compress");
        var channel = new ReplayChannel(Fixture);
        var audit = new List<S7CommAuditEntry>();
        S7CommConnection Connect() => S7CommConnection.ConnectAsync(channel, "plcsim", 0, 2, options: new S7CommOptions
        {
            AllowWrite = true, AllowStateChange = true, AllowDownload = true, Audit = audit.Add,
        }).GetAwaiter().GetResult();

        using (var plc = Connect())
        {
            var r = plc.WriteValuesAsync(new Dictionary<string, string>
            {
                ["MW100:INT"] = "-5", ["MD104:REAL"] = "1.5", ["M110.3"] = "TRUE", ["MB140:STRING[10]"] = "'abc'", ["QB0"] = "16#0F",
            }).GetAwaiter().GetResult();
            c.Eq("-5", r[0].Value, "MW100 read back");
            c.Eq("9", r[0].Before, "MW100 before");
            c.Eq("1.5", r[1].Value, "MD104");
            c.Eq("TRUE", r[2].Value, "M110.3");
            c.Eq("'abc'", r[3].Value, "string");
            c.True(r.Take(4).All(x => x.Error is null), "no errors on bit memory");
            c.True(r[4].Error?.Contains("16#0C", StringComparison.Ordinal) == true, "QB0 overwritten by the program: " + r[4].Error);
            c.Eq(5, audit.Count, "one audit entry per address");
            c.Eq("RUN", audit[0].OperatingState, "state in the audit entry");
        }
        using (var plc = Connect())
        {
            var clock = plc.SetClockAsync(new DateTime(2026, 6, 15, 10, 20, 30, 120)).GetAwaiter().GetResult();
            c.True(clock is { Year: 2026, Month: 6, Day: 15, Hour: 10, Minute: 20, Second: 30 }, "clock read back: " + clock);
        }
        foreach (var (request, want) in new[]
                 {
                     (S7CommStateRequest.Stop, "STOP"), (S7CommStateRequest.WarmRestart, "RUN"),
                     (S7CommStateRequest.Stop, "STOP"), (S7CommStateRequest.ColdRestart, "RUN"),
                 })
        {
            using var plc = Connect();
            c.Eq(want, plc.SetOperatingStateAsync(request).GetAwaiter().GetResult(), request.ToString());
        }
        using (var plc = Connect())
        {
            var d = plc.DownloadBlocksAsync([Convert.FromHexString(Fc99)], inRun: true).GetAwaiter().GetResult();
            c.Eq(1, d.Count, "downloaded blocks");
            c.Eq("FC99", d[0].Block.Type + d[0].Block.Number, "block in the CPU");
            c.Eq(58, d[0].Block.Mc7Length, "MC7 length read back");
            c.Eq(null, d[0].Backup, "FC99 was new: no backup");
        }
        using (var plc = Connect())
        {
            var backup = plc.DeleteBlockAsync("FC", 99, inRun: true).GetAwaiter().GetResult();
            c.Eq(Fc99, Convert.ToHexString(backup), "deleted block saved as it was downloaded");
        }
        using (var plc = Connect())
            plc.CompressMemoryAsync().GetAwaiter().GetResult();
        c.Eq(5 + 1 + 4 + 3, audit.Count, "audit entries of the session");
        c.True(audit.All(a => a.Error is null || a.Target.StartsWith("QB0", StringComparison.Ordinal)), "only QB0 differs");
        c.Done();
    }

    [Test]
    public static void Encoder()
    {
        var c = new Check("S7comm value encoder (inverse of the formatter)");
        foreach (var (address, value, hex) in new[]
                 {
                     ("MW0:INT", "-5", "FFFB"), ("MD0:DINT", "L#100000", "000186A0"), ("MD0:REAL", "1.5", "3FC00000"),
                     ("MB0", "16#0F", "0F"), ("MW0", "16#ABCD", "ABCD"), ("MW0", "-1", "FFFF"), ("MD0:DEC", "65536", "00010000"),
                     ("MW0:S5TIME", "S5T#2S", "0200"), ("MW0:S5TIME", "S5T#1H", "3360"), ("MW0:S5TIME", "S5T#10MS", "0001"),
                     ("MD0:TIME", "T#1H2M", "0038C340"), ("MD0:TIME", "T#-1S", "FFFFFC18"), ("MW0:DATE", "D#2026-12-20", "34BE"),
                     ("MD0:TOD", "TOD#12:34:56.789", "02B32C95"), ("MB0:CHAR", "'A'", "41"),
                     ("MB0:DT", "DT#2026-12-20-18:30:00.5", "2612201830005001"),
                     ("MB0:STRING[4]", "'ab'", "040261620000"), ("MB0:BYTES[2]", "16#0102", "0102"), ("M0.0", "TRUE", "01"),
                 })
        {
            var a = S7Address.Parse(address);
            var bytes = S7Encode.Value(a, value);
            c.Eq(hex, Convert.ToHexString(bytes), address + " = " + value);
            c.Eq(hex, Convert.ToHexString(S7Encode.Value(a, S7Values.Format(a, bytes))), address + ": the formatted value encodes again");
        }
        foreach (var (address, value) in new[]
                 {
                     ("MW0:INT", "40000"), ("MB0", "300"), ("MB0:STRING[2]", "'abc'"), ("MW0:S5TIME", "S5T#3H"),
                     ("MB0:BYTES[2]", "16#01"), ("M0.0", "2"), ("T5", "S5T#1S"), ("MW0:DATE", "D#1989-12-31"),
                 })
        {
            try
            {
                S7Encode.Value(S7Address.Parse(address), value);
                c.Fail(address + " = " + value + " should be refused");
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                c.True(true, address + " = " + value + " refused");
            }
        }
        c.Done();
    }
}
