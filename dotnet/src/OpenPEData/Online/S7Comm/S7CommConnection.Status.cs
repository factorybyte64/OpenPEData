using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

public sealed partial class S7CommConnection
{
    /// <summary>Connects over S7comm and reads the family of the CPU from its identification (SZL 16#0011).
    /// Returns null when the address does not answer over S7comm; no password is sent.</summary>
    public static async Task<S7CommFamily?> DetectFamilyAsync(string host, S7CommOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options = (options ?? new S7CommOptions()) with { Password = null };
        try
        {
            await using var plc = await ConnectAsync(host, options, cancellationToken).ConfigureAwait(false);
            var ident = await plc.ReadSzlAsync(0x0011, 1, cancellationToken).ConfigureAwait(false);
            var order = ident.Records.Where(r => r.Length >= 22).Select(r => S7Read.Text(r, 2, 20)).FirstOrDefault();
            return S7CommTexts.Family(order);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is PlcConnectionException or
                                      System.Net.Sockets.SocketException or System.IO.IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The operating state as a stream: first the current state, then each change of the operating state or of the
    /// mode selector. Polls SZL 16#0424 and 16#0232 every <paramref name="interval"/> (default 1 s) until cancelled.</summary>
    public async IAsyncEnumerable<S7CommStateChange> WatchOperatingStateAsync(TimeSpan? interval = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Status, "the operating state");
        var wait = interval ?? TimeSpan.FromSeconds(1);
        if (wait <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval), "the interval must be positive");
        S7CommStateChange? last = null;
        while (true)
        {
            var state = await ReadSzlAsync(0x0424, 0, cancellationToken).ConfigureAwait(false);
            string? selector = null;
            try
            {
                var protection = await ReadSzlAsync(0x0232, 4, cancellationToken).ConfigureAwait(false);
                if (protection.Records.FirstOrDefault(r => r.Length >= 10) is { } pr)
                    selector = S7CommTexts.ModeSelector(S7Read.U16(pr, 8));
            }
            catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
            {
            }
            var now = new S7CommStateChange
            {
                Time = DateTime.Now,
                OperatingState = state.Records.FirstOrDefault(r => r.Length >= 4) is { } st ? S7CommTexts.OperatingState(st[3]) : "",
                ModeSelector = selector,
                Previous = last?.OperatingState,
            };
            if (last is null || now.OperatingState != last.OperatingState || now.ModeSelector != last.ModeSelector)
            {
                last = now;
                yield return now;
            }
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the status of the CPU: operating state, mode selector, protection, identification, LEDs, cycle
    /// time, clock and memory. Lists the CPU does not offer are left out and named in <see cref="S7CommStatus.Problems"/>.</summary>
    public async Task<S7CommStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Status, "the status of the CPU");
        var problems = new List<string>();
        async Task<S7CommSzl?> Szl(int id, int index)
        {
            try
            {
                return await ReadSzlAsync(id, index, cancellationToken).ConfigureAwait(false);
            }
            catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
            {
                problems.Add($"SZL 16#{id:X4} index {index}: {e.Message}");
                return null;
            }
        }

        var state = await Szl(0x0424, 0).ConfigureAwait(false);
        var protection = await Szl(0x0232, 4).ConfigureAwait(false);
        var ident = await Szl(0x0011, 0).ConfigureAwait(false);
        var components = await Szl(0x001C, 0).ConfigureAwait(false);
        var leds = await Szl(0x0019, 0).ConfigureAwait(false);
        var ob1 = await Szl(0x0222, 1).ConfigureAwait(false);
        var memory = await Szl(0x0013, 0).ConfigureAwait(false);
        DateTime? clock = null;
        try
        {
            clock = await ReadClockAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
        {
            problems.Add("clock: " + e.Message);
        }

        var status = new S7CommStatus { PduLength = PduLength, Clock = clock, Problems = problems };
        if (state?.Records.FirstOrDefault(r => r.Length >= 4) is { } st)
            status = status with { OperatingState = S7CommTexts.OperatingState(st[3]) };
        if (protection?.Records.FirstOrDefault(r => r.Length >= 10) is { } pr)
            status = status with
            {
                ConfiguredProtectionLevel = S7Read.U16(pr, 4) is var cp and > 0 ? cp : null,
                ProtectionLevel = S7Read.U16(pr, 6) is var vp and > 0 ? vp : null,
                ModeSelector = S7CommTexts.ModeSelector(S7Read.U16(pr, 8)),
            };
        if (ident is not null)
        {
            foreach (var r in ident.Records.Where(r => r.Length >= 28))
            {
                int index = S7Read.U16(r, 0);
                string order = S7Read.Text(r, 2, 20);
                if (index == 1)
                    status = status with
                    {
                        OrderNumber = order.Length > 0 ? order : status.OrderNumber,
                        HardwareVersion = S7Read.U16(r, 24) is var hw and > 0 ? hw.ToString() : null,
                    };
                else if (index == 7 && r[24] == (byte)'V')
                    status = status with { Firmware = $"V{r[25]}.{r[26]}.{r[27]}" };
            }
        }
        if (components is not null)
        {
            foreach (var r in components.Records.Where(r => r.Length >= 34))
            {
                string Text() => S7Read.Text(r, 2, 32) is { Length: > 0 } t ? t : null!;
                status = S7Read.U16(r, 0) switch
                {
                    1 => status with { StationName = Text() },
                    2 => status with { ModuleName = Text() },
                    3 => status with { PlantDesignation = Text() },
                    5 => status with { SerialNumber = Text() },
                    7 => status with { ModuleType = Text() },
                    8 => status with { MemoryCardSerialNumber = Text() },
                    11 => status with { Location = Text() },
                    _ => status,
                };
            }
        }
        status = status with { Family = S7CommTexts.Family(status.OrderNumber) };
        if (leds is not null)
            status = status with
            {
                Leds = leds.Records.Where(r => r.Length >= 4)
                    .Select(r => new S7CommLed(S7CommTexts.Led(r[1]), r[2] != 0, r[3] != 0)).ToList(),
            };
        if (ob1?.Records.FirstOrDefault(r => r.Length >= 12) is { } ob && ob[3] == 1)
            status = status with
            {
                CycleTimeMs = S7Read.U16(ob, 6),
                MinCycleTimeMs = S7Read.U16(ob, 8),
                MaxCycleTimeMs = S7Read.U16(ob, 10),
            };
        if (memory is not null)
            status = status with { Memory = Memories(memory.Records) };
        return status;
    }

    static List<S7CommMemory> Memories(IReadOnlyList<byte[]> records)
    {
        // record: index, code, size, mode, granu, ber1, belegt1, block1, ber2, belegt2, block2
        var list = new List<S7CommMemory>();
        foreach (var r in records.Where(r => r.Length >= 36))
        {
            string? name = S7Read.U16(r, 0) switch
            {
                1 => "Work memory",
                2 => "Load memory (integrated)",
                3 => "Load memory (memory card)",
                _ => null,
            };
            long size = S7Read.U32(r, 4);
            if (name is null || S7Read.U16(r, 2) == 0 || size == 0) continue;
            long used = (long)S7Read.U32(r, 16) + S7Read.U32(r, 28);
            long free = Math.Max(S7Read.U32(r, 20), S7Read.U32(r, 32));
            list.Add(new S7CommMemory(name, size, used, free));
        }
        return list;
    }
}

/// <summary>Texts of the codes in system status lists.</summary>
internal static class S7CommTexts
{
    public static string OperatingState(byte code) => (code & 0x0F) switch
    {
        1 or 2 or 3 or 4 => "STOP",
        5 or 6 or 7 => "STARTUP",
        8 or 9 => "RUN",
        10 => "HALT",
        13 => "DEFECTIVE",
        15 => "NO POWER",
        var c => "UNKNOWN (" + c + ")",
    };

    public static string? ModeSelector(int code) => code switch
    {
        1 => "RUN",
        2 => "RUN-P",
        3 => "STOP",
        4 => "MRES",
        _ => null,
    };

    public static string Led(byte id) => id switch
    {
        1 => "SF",
        2 => "INTF",
        3 => "EXTF",
        4 => "RUN",
        5 => "STOP",
        6 => "FRCE",
        7 => "CRST",
        8 => "BAF",
        9 => "USR",
        10 => "USR1",
        11 => "BUS1F",
        12 => "BUS2F",
        13 => "REDF",
        14 => "MSTR",
        15 => "RACK0",
        16 => "RACK1",
        17 => "RACK2",
        18 => "IFM1F",
        19 => "IFM2F",
        20 => "BUS3F",
        21 => "MAINT",
        _ => "LED " + id,
    };

    public static S7CommFamily Family(string? order)
    {
        if (order is null || !order.StartsWith("6ES7 ", StringComparison.Ordinal) || order.Length < 8) return S7CommFamily.Other;
        var t = order.Substring(5, 3);
        return t[0] switch
        {
            '3' => S7CommFamily.S7_300,
            '4' => S7CommFamily.S7_400,
            '2' => S7CommFamily.S7_1200,
            '5' => S7CommFamily.S7_1500,
            _ when t is "151" or "154" => S7CommFamily.Et200Cpu,
            _ when t is "671" => S7CommFamily.WinAc,
            _ => S7CommFamily.Other,
        };
    }
}
