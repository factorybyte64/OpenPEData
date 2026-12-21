using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

public sealed partial class S7CommConnection
{
    /// <summary>A module record of the system status lists 16#xx91: rack or DP station, slot, submodule, logical address,
    /// configured and actual type, I/O state and area.</summary>
    sealed record ModuleRecord(int Adr1, int Slot, int SubSlot, int Address, int Configured, int Actual, int State, int Area)
    {
        public bool Distributed => ((Area >> 4) & 7) == 2;

        public bool Output => (State >> 8) == 0xB5;
    }

    /// <summary>Reads everything the CPU tells about its station, without a project: status and identification, the
    /// modules of the racks (system status lists 16#0D91, 16#0591, 16#0E91 and the address table of SDB 1), the DP master
    /// systems with the state of their stations (16#0A91, 16#0092, 16#0292, 16#0692), the PROFINET IO systems and the
    /// interface settings from the system data blocks, system areas, block types and the last change of the operating
    /// state. Reads only; lists and blocks the CPU does not deliver are named in <see cref="S7CommStation.NotDelivered"/>.
    /// The system data blocks are read only when the connection offers the upload.</summary>
    public async Task<S7CommStation> GetStationAsync(CancellationToken cancellationToken = default)
    {
        var status = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var missing = new List<string>(status.Problems);

        async Task<S7CommSzl?> Szl(int id, int index)
        {
            try
            {
                return await ReadSzlAsync(id, index, cancellationToken).ConfigureAwait(false);
            }
            catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
            {
                missing.Add($"SZL 16#{id:X4} index 16#{index:X4}: {e.Message}");
                return null;
            }
        }

        // module records of the central racks, the interfaces and the distributed I/O
        var records = new List<ModuleRecord>();
        foreach (var (id, index) in new[] { (0x0D91, 0), (0x0591, 0), (0x0E91, 0) })
            if (await Szl(id, index).ConfigureAwait(false) is { } list)
                foreach (var r in list.Records.Where(r => r.Length >= 16))
                {
                    var m = new ModuleRecord(S7Read.U16(r, 0), r[2], r[3], S7Read.U16(r, 4), S7Read.U16(r, 6), S7Read.U16(r, 8),
                        S7Read.U16(r, 12), S7Read.U16(r, 14));
                    if (!records.Any(x => x.Adr1 == m.Adr1 && x.Slot == m.Slot && x.SubSlot == m.SubSlot && x.Address == m.Address && x.State == m.State))
                        records.Add(m);
                }
        var masters = await Szl(0x0A91, 0).ConfigureAwait(false);

        // system data blocks
        var sdbs = new List<S7CommSystemDataBlock>();
        var blocks = new Dictionary<int, Mc7Block>();
        if ((Capabilities & S7CommCapabilities.Upload) != 0)
        {
            try
            {
                foreach (var b in (await GetBlocksAsync(false, cancellationToken).ConfigureAwait(false)).Where(b => b.Type == "SDB"))
                    try
                    {
                        blocks[b.Number] = await ReadBlockAsync("SDB", b.Number, cancellationToken).ConfigureAwait(false);
                    }
                    catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
                    {
                        missing.Add($"SDB {b.Number}: {e.Message}");
                    }
            }
            catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
            {
                missing.Add("block list: " + e.Message);
            }
        }
        else
            missing.Add("system data blocks: the connection offers no upload");

        IReadOnlyList<Mc7SdbAddress> addresses = blocks.TryGetValue(1, out var sdb1) ? Mc7SystemData.Addresses(sdb1) : [];
        IReadOnlyList<Mc7SdbSlot> slots = sdb1 is null ? [] : Mc7SystemData.Slots(sdb1);
        var ethernet = new List<Mc7SdbEthernet>();
        var profibus = new List<Mc7SdbProfibus>();
        var sdbOf = new Dictionary<object, int>();
        var ioSystems = new List<Mc7SdbIoSystem>();
        foreach (var (number, block) in blocks.OrderBy(b => b.Key))
        {
            var content = new List<string>();
            if (number == 1 && addresses.Count > 0) content.Add("addresses of the central modules");
            if (number >= 1000 && Mc7SystemData.Ethernet(block) is { } e) { ethernet.Add(e); sdbOf[e] = number; content.Add("Ethernet interface"); }
            if (number >= 2000 && Mc7SystemData.Profibus(block) is { } p) { profibus.Add(p); sdbOf[p] = number; content.Add("PROFIBUS bus parameters"); }
            if (number is >= 1000 and < 2000 && Mc7SystemData.IoSystem(block) is { Devices.Count: > 0 } io)
            {
                ioSystems.Add(io);
                content.Add("PROFINET IO devices");
            }
            sdbs.Add(new S7CommSystemDataBlock(number, block.LoadLength, string.Join(", ", content)));
        }

        // interfaces of the CPU module (submodules of the CPU slot) and their positions
        int cpuSlot = Slot;
        var pn = ethernet.FirstOrDefault(e => e.Slot == cpuSlot);
        int? TypeAt(int subSlot) => records.FirstOrDefault(r => !r.Distributed && r.Slot == cpuSlot && r.SubSlot == subSlot)?.Configured;
        // ports follow the Ethernet interface as further submodules of another type (X2 P1, X2 P2)
        string SubPosition(int subSlot) =>
            pn is not null && subSlot > pn.SubSlot && TypeAt(subSlot) is { } t && t != TypeAt(pn.SubSlot)
                ? $"X{pn.SubSlot} P{subSlot - pn.SubSlot}"
                : $"X{subSlot}";
        bool IsPort(int subSlot) => SubPosition(subSlot).Contains(" P", StringComparison.Ordinal);

        // central racks
        var racks = new List<S7CommStationRack>();
        foreach (var rack in records.Where(r => !r.Distributed).GroupBy(r => r.Adr1 & 0xFF).OrderBy(g => g.Key))
        {
            var modules = new List<S7CommStationModule>();
            foreach (var g in rack.GroupBy(r => (r.Slot, r.SubSlot)).OrderBy(g => g.Key.Slot).ThenBy(g => g.Key.SubSlot))
            {
                var (slot, sub) = g.Key;
                var first = g.First();
                string source = sub > 0 ? "SZL 16#0591" : "SZL 16#0D91";
                S7CommAddressRange? inputs = null, outputs = null;
                int? diagnostic = null;
                string kind;
                if (sub > 0)
                {
                    kind = IsPort(sub) ? "Port"
                        : ethernet.Any(e => e.Slot == slot && e.SubSlot == sub) ? "Interface (Industrial Ethernet)"
                        : profibus.Any(p => p.Slot == slot && p.SubSlot == sub) ? "Interface (PROFIBUS DP)"
                        : "Interface";
                    diagnostic = first.Address == 0x7FFF ? null : first.Address;
                }
                else if (rack.Key == Rack && slot == cpuSlot)
                    kind = "CPU";
                else
                {
                    foreach (var r in g.Where(r => r.Address != 0x7FFF))
                    {
                        var entry = addresses.FirstOrDefault(a => a.LogicalAddress == r.Address && a.Output == r.Output && a.Slot == slot);
                        var range = new S7CommAddressRange(r.Address, entry?.Length);
                        if (r.Output) outputs = range; else inputs = range;
                        if (entry is not null && !source.Contains("SDB", StringComparison.Ordinal)) source += ", SDB 1";
                    }
                    kind = inputs is not null && outputs is not null ? "Input/output module"
                        : inputs is not null ? "Input module" : outputs is not null ? "Output module" : "Module";
                }
                modules.Add(new S7CommStationModule
                {
                    Slot = slot,
                    SubSlot = sub,
                    Position = sub == 0 ? slot.ToString(CultureInfo.InvariantCulture) : SubPosition(sub),
                    Kind = kind,
                    TypeCode = first.Configured,
                    ActualTypeCode = first.Actual != first.Configured ? first.Actual : null,
                    Inputs = inputs,
                    Outputs = outputs,
                    DiagnosticAddress = diagnostic,
                    State = ModuleState(first.State),
                    Source = source,
                });
            }
            // occupied slots without addresses (power supply) from the module records of SDB 1
            if (rack.Key == Rack)
                foreach (var s in slots.Where(s => !modules.Any(m => m.Slot == s.Slot)))
                    modules.Add(new S7CommStationModule
                    {
                        Slot = s.Slot,
                        Position = s.Slot.ToString(CultureInfo.InvariantCulture),
                        Kind = s.Slot == 1 && cpuSlot == 2 ? "Power supply" : "Module without addresses",
                        Source = "SDB 1",
                    });
            racks.Add(new S7CommStationRack(rack.Key, [.. modules.OrderBy(m => m.Slot).ThenBy(m => m.SubSlot)]));
        }

        // DP master systems
        var subsystems = new List<S7CommStationSubsystem>();
        var distributed = records.Where(r => r.Distributed).ToList();
        var systemNumbers = distributed.Select(r => r.Adr1 >> 8).ToList();
        var masterOf = new Dictionary<int, string>();
        if (masters is not null)
            foreach (var r in masters.Records.Where(r => r.Length >= 16))
            {
                int system = r[0], slot = r[2], sub = r[3];
                masterOf[system] = sub == 0 ? slot.ToString(CultureInfo.InvariantCulture) : $"{slot} {SubPosition(sub)}";
                systemNumbers.Add(system);
            }
        foreach (var system in systemNumbers.Distinct().Order())
        {
            var configured = await Szl(0x0092, system).ConfigureAwait(false);
            var present = await Szl(0x0292, system).ConfigureAwait(false);
            var fault = await Szl(0x0692, system).ConfigureAwait(false);
            var numbers = distributed.Where(r => r.Adr1 >> 8 == system).Select(r => r.Adr1 & 0xFF).ToList();
            numbers.AddRange(Stations(configured));
            var stations = new List<S7CommStationDevice>();
            foreach (var number in numbers.Distinct().Order())
            {
                var own = distributed.Where(r => r.Adr1 == ((system << 8) | number)).OrderBy(r => r.Slot).ThenBy(r => r.SubSlot).ToList();
                var head = own.FirstOrDefault(r => r.Slot == 0);
                var modules = new List<S7CommStationModule>();
                foreach (var g in own.Where(r => r.Slot > 0).GroupBy(r => (r.Slot, r.SubSlot)))
                {
                    var first = g.First();
                    bool interfaceModule = head is not null && first.Configured == head.Configured;
                    S7CommAddressRange? inputs = null, outputs = null;
                    if (!interfaceModule)
                        foreach (var r in g.Where(r => r.Address != 0x7FFF))
                            if (r.Output) outputs = new(r.Address, null); else inputs = new(r.Address, null);
                    modules.Add(new S7CommStationModule
                    {
                        Slot = g.Key.Slot,
                        SubSlot = g.Key.SubSlot,
                        Position = g.Key.SubSlot == 0 ? g.Key.Slot.ToString(CultureInfo.InvariantCulture) : $"{g.Key.Slot}.{g.Key.SubSlot}",
                        Kind = interfaceModule ? "Interface module"
                            : inputs is not null && outputs is not null ? "Input/output module"
                            : inputs is not null ? "Input module" : outputs is not null ? "Output module" : "Module",
                        TypeCode = first.Configured,
                        ActualTypeCode = first.Actual != first.Configured ? first.Actual : null,
                        Inputs = inputs,
                        Outputs = outputs,
                        DiagnosticAddress = interfaceModule && first.Address != 0x7FFF ? first.Address : null,
                        State = ModuleState(first.State),
                        Source = "SZL 16#0E91",
                    });
                }
                stations.Add(new S7CommStationDevice
                {
                    Number = number,
                    DiagnosticAddress = head is { Address: not 0x7FFF } ? head.Address : null,
                    State = StationState(number, configured, present, fault),
                    Modules = modules,
                    Source = "SZL 16#0E91, 16#0092, 16#0292, 16#0692",
                });
            }
            subsystems.Add(new S7CommStationSubsystem
            {
                Kind = "PROFIBUS DP",
                Number = system,
                Master = masterOf.GetValueOrDefault(system, ""),
                Stations = stations,
                Source = "SZL 16#0A91, 16#0E91",
            });
        }

        // PROFINET IO systems from the system data blocks
        foreach (var io in ioSystems.GroupBy(s => s.Number))
        {
            var devices = io.SelectMany(s => s.Devices).GroupBy(d => d.Number).Select(g => g.First()).OrderBy(d => d.Number);
            var master = pn is null ? "" : $"{pn.Slot} X{pn.SubSlot}";
            subsystems.Add(new S7CommStationSubsystem
            {
                Kind = "PROFINET IO",
                Number = io.Key,
                Master = master,
                Stations = [.. devices.Select(d => new S7CommStationDevice
                {
                    Number = d.Number,
                    Name = d.Name,
                    IpAddress = d.IpAddress,
                    Source = "SDB " + string.Join(", ", sdbs.Where(b => b.Content.Contains("PROFINET", StringComparison.Ordinal)).Select(b => b.Number)),
                })],
                Source = "system data blocks",
            });
        }

        // interfaces of the CPU
        var interfaces = new List<S7CommStationInterface>();
        foreach (var r in records.Where(r => !r.Distributed && r.Slot == cpuSlot && r.SubSlot > 0 && !IsPort(r.SubSlot))
                     .GroupBy(r => r.SubSlot).Select(g => g.First()).OrderBy(r => r.SubSlot))
        {
            var e = ethernet.FirstOrDefault(x => x.Slot == r.Slot && x.SubSlot == r.SubSlot);
            var p = profibus.FirstOrDefault(x => x.Slot == r.Slot && x.SubSlot == r.SubSlot);
            interfaces.Add(new S7CommStationInterface
            {
                Position = SubPosition(r.SubSlot),
                Kind = e is not null ? "Industrial Ethernet" : p is not null ? "PROFIBUS" : "",
                Address = p?.Address,
                BaudRate = p?.BaudRate ?? "",
                HighestAddress = p?.HighestAddress,
                IpAddress = e?.IpAddress ?? "",
                SubnetMask = e?.SubnetMask ?? "",
                Router = e?.Router ?? "",
                DeviceName = e?.DeviceName ?? "",
                Source = "SZL 16#0591" + (e is not null ? $", SDB {sdbOf[e]}" : "") + (p is not null ? $", SDB {sdbOf[p]}" : ""),
            });
        }

        // properties
        var properties = new List<S7CommStationProperty>();
        foreach (var m in status.Memory)
            properties.Add(new("Memory", m.Name, $"{m.Size} bytes" + (m.Used is { } u ? $", {u} used" : ""), "SZL 16#0013"));
        if (await Szl(0x0014, 0).ConfigureAwait(false) is { } areas)
            foreach (var r in areas.Records.Where(r => r.Length >= 8))
                if (AreaName(S7Read.U16(r, 0)) is { } name)
                {
                    int n = S7Read.U16(r, 4), retentive = S7Read.U16(r, 6);
                    properties.Add(new("System areas", name, n.ToString(CultureInfo.InvariantCulture)
                        + (retentive > 0 ? $" ({retentive} retentive)" : ""), "SZL 16#0014"));
                }
        if (await Szl(0x0015, 0).ConfigureAwait(false) is { } types)
        {
            var names = types.Records.Where(r => r.Length >= 2).Select(r => BlockTypeName(r[0])).OfType<string>().ToList();
            if (names.Count > 0)
                properties.Add(new("Blocks", "Block types", string.Join(", ", names), "SZL 16#0015"));
        }
        if (await Szl(0x0124, 0).ConfigureAwait(false) is { } change && change.Records.FirstOrDefault(r => r.Length >= 20) is { } c)
        {
            int eventId = S7Read.U16(c, 0);
            var time = S7Bcd.DateAndTime(c.AsSpan(12, 8));
            properties.Add(new("Operating state", "Last change", S7CommEvents.Text(eventId)
                + (time is { } t ? " at " + t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : ""), "SZL 16#0124"));
        }
        if (status.CycleTimeMs is { } cycle)
            properties.Add(new("Cycle", "OB 1 cycle time", $"{cycle} ms (shortest {status.MinCycleTimeMs} ms, longest {status.MaxCycleTimeMs} ms)", "SZL 16#0222"));

        return new S7CommStation
        {
            Status = status,
            Racks = racks,
            Subsystems = subsystems,
            Interfaces = interfaces,
            Properties = properties,
            SystemData = sdbs,
            NotDelivered = missing,
        };
    }

    /// <summary>The I/O state word of a module record: bit 0 fault, bit 1 present, bit 2 not available, bit 3 disabled.</summary>
    static string ModuleState(int state) =>
        (state & 0x08) != 0 ? "disabled"
        : (state & 0x04) != 0 ? "not available"
        : (state & 0x01) != 0 ? "fault"
        : (state & 0x02) != 0 ? "OK" : "";

    /// <summary>The station numbers whose bit is set in a station list (16#xx92): bit 0 of byte 0 is station 1.</summary>
    static IEnumerable<int> Stations(S7CommSzl? list)
    {
        if (list?.Records.FirstOrDefault() is not { } r) yield break;
        for (int i = 0; i < r.Length * 8; i++)
            if ((r[i / 8] & (1 << (i % 8))) != 0)
                yield return i + 1;
    }

    static string StationState(int number, S7CommSzl? configured, S7CommSzl? present, S7CommSzl? fault)
    {
        if (configured is null || !Stations(configured).Contains(number)) return "";
        if (present is not null && !Stations(present).Contains(number)) return "failed";
        if (fault is not null && Stations(fault).Contains(number)) return "fault";
        return present is null ? "" : "OK";
    }

    static string? AreaName(int index) => index switch
    {
        1 => "Process image inputs (bytes)",
        2 => "Process image outputs (bytes)",
        3 => "Bit memory (count)",
        4 => "Timers",
        5 => "Counters",
        6 => "Logical address area (bytes)",
        7 => "Local data (bytes)",
        8 => "Bit memory (bytes)",
        9 => "Local data (kbytes)",
        _ => null,
    };

    static string? BlockTypeName(byte code) => code switch
    {
        0x08 => "OB",
        0x0A => "DB",
        0x0B => "SDB",
        0x0C => "FC",
        0x0E => "FB",
        _ => null,
    };
}
