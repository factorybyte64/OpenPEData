using System.Buffers.Binary;
using System.Globalization;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The times that the CPU has besides the settings of a PROFIBUS subnet. All of them follow from the bus parameters, so nothing in the records
/// stays unexplained when they agree; otherwise the records count as partly decoded.
/// </summary>
internal sealed class ProfibusTiming
{
    // offsets in the contents of the blocks: bus parameter set and master parameter set
    const int Tslot = 6, SetupTime = 13, Baud = 16, Retries = 17, Layout = 18, Fixed = 20, IsMaster = 23, WithSlaves = 25, PollTimeout = 26, ControlTime = 28;
    const int Isochronous = 4, CycleTime = 10, Answers = 22, SlaveTime = 40, Watchdog = 46, Reserve = 50, Tid1 = 70, Tid2 = 72; // zero when the cables are taken into account

    readonly byte[] _bus, _master;
    readonly int _baud;

    ProfibusTiming(byte[] bus, byte[] master, int baud) => (_bus, _master, _baud) = (bus, master, baud);

    /// <summary>The times of an interface, null when a record is missing or the transmission speed is unknown.</summary>
    public static ProfibusTiming? Of(PObject o)
    {
        byte[] Content(int number) => o.Records().Where(r => r.Number == number).SelectMany(r => NetworkRecords.Blocks(r.Data)).FirstOrDefault(b => b.Type == number).Content ?? [];
        byte[] bus = Content(NetworkRecords.BusParameterSet), master = Content(NetworkRecords.MasterParameterSet);
        return bus.Length == 34 && master.Length == 78 && NetworkRecords.BaudRate(bus[Baud]) is > 0 and var baud ? new(bus, master, baud) : null;
    }

    static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at));

    static long U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));

    /// <summary>The part of the typical rotation time that does not depend on the slaves, in bit times.</summary>
    int? Overhead
    {
        get
        {
            const int Frames = 198, ShortestPause = 84, PauseMicroseconds = 40;
            int pauses = Math.Max(2 * U16(_master, Tid1), PauseMicroseconds * (_baud / 1000) / 1000);
            // with the shortest setup time the pauses are a little longer; the times between that and the next known case are not measured
            if (pauses < ShortestPause) { if (_bus[SetupTime] != 1) return null; pauses = ShortestPause; }
            return 2 * U16(_bus, Tslot) - U16(_master, Tid2) + Frames + pauses;
        }
    }

    /// <summary>The typical rotation time of the token in bit times; in isochronous mode it is the cycle time.</summary>
    public long? TypicalRotation => _master[Isochronous] switch
    {
        0 when Overhead is { } overhead => U16(_master, SlaveTime) + overhead,
        1 => U32(_master, CycleTime) * _baud / 1_000_000,
        _ => null
    };

    static long Ceiling(long value, long by) => (value + by - 1) / by;

    const int MostCycles = 255;

    /// <summary>The cycles in which a slave has to answer: three watchdog times, at most 255.</summary>
    public long? AnswerCycles => TypicalRotation is > 0 and var typical ? Math.Min(MostCycles, Ceiling(3 * U32(_master, Watchdog), typical)) : null;

    /// <summary>
    /// The typical rotation time as a parameter. The CPU does not hold it, and the calculation is right for one master only, so it is given
    /// out when the number of cycles that the CPU has (null: none) confirms it; otherwise the parameter has the reason and no value.
    /// </summary>
    public HardwareParameter Typical(int? cycles)
    {
        const string Group = "Bus parameters", Name = "Typical Ttr (calculated)";
        return TypicalRotation is { } typical && (IsIsochronous || cycles is < MostCycles && cycles == AnswerCycles)
            ? new(Group, Name, typical.ToString(CultureInfo.InvariantCulture), "t_Bit", "PbTtrTypical", typical.ToString(CultureInfo.InvariantCulture))
            : new(Group, Name, "not known: the CPU does not hold it, and nothing in the CPU confirms the calculation");
    }

    /// <summary>True when the master works in isochronous mode.</summary>
    public bool IsIsochronous => _master[Isochronous] == 1;

    /// <summary>The records of an interface that is not connected to a bus: always the same.</summary>
    static readonly (byte[] Bus, byte[] Master) WithoutBus = (
        Convert.FromHexString("00000000" + "1388019F000B00960001057E06020000FF0000010000000C000300000000"),
        Convert.FromHexString("0000" + "0000" + "00FF00000000000000000002FF01000002020000000A000900090000000000FF00000000024A000000000000186A006C00000000000200010202020202010F040014003C019000000000"));

    /// <summary>True when the records hold nothing else than the settings and the times that follow from them.</summary>
    public bool IsComplete
    {
        get
        {
            if (_bus.AsSpan().SequenceEqual(WithoutBus.Bus) && _master.AsSpan().SequenceEqual(WithoutBus.Master)) return true;
            long milliseconds = U32(_master, Watchdog) * 1000 / _baud, answers = Ceiling(300 * U32(_master, Watchdog), _baud), poll = U16(_bus, PollTimeout);
            byte retries = _bus[Retries];
            bool isochronous = IsIsochronous;
            // the poll timeout: three watchdog times or as many as are needed for more than 200 ms; the time at Reserve: none or a multiple of the answer time above 100
            static bool Above(long value, long unit, long limit) => unit > 0 && value == (limit / unit + 1) * unit;
            // in isochronous mode: the additional passive devices, the time of the cycle that is left, and an answer time that is one step longer
            int extra = isochronous ? _master[5] : 0;
            byte[] end = [0, 0, 0, 0, isochronous ? (byte)0x0A : (byte)0, retries, 0, 1, 2, 2, 2, 2, 2, 1, 0x0F, 4];
            byte[] start = isochronous ? [0, 2, 2, 1] : _master[2] is 1 or 2 ? [0xFF, 0xFF, 0xFF, 1] : [0, 2, 0xFF, 1];
            bool Zero(byte[] b, int at, int count) => b.AsSpan(at, count).IndexOfAnyExcept((byte)0) < 0;
            bool Answer(long a) => a == answers || isochronous && a == answers + 1;
            // two more times behind it: the same, but longer with a longer initial slot time, by an own profile or optical link modules
            int longer = U16(_master, Answers + 4);
            const int Longest = ushort.MaxValue - 1;
            bool others = longer == U16(_master, Answers + 6) && (Answer(longer) || !isochronous && longer >= Math.Min(answers, Longest));
            return Zero(_bus, Layout, 2) && _bus[IsMaster] <= 1 && _bus.AsSpan(Fixed, 5).SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0, 0, _bus[IsMaster], 0]) && _bus[WithSlaves] <= 1 && Zero(_bus, ControlTime + 2, 4)
                && (poll == Math.Min(3 * milliseconds, ushort.MaxValue) || Above(poll, milliseconds, 200)) && U16(_bus, ControlTime) == (ushort)(6 * milliseconds / 10 + 1)
                && Zero(_master, 0, 2) && (isochronous
                    ? _master[Isochronous - 1] == 1 && U32(_master, 6) < U32(_master, CycleTime) && _master[18] == 0 && U16(_master, 32) == 0x8000 && _master[34] == 0x80 && _master[35] > extra && U16(_master, 36) == 0x3A02
                    : _master[Isochronous - 1] == 0 && _master[5] == 0xFF && Zero(_master, 6, 8) && Zero(_master, 18, 2) && Zero(_master, 32, 3) && _master[35] == 0xFF && Zero(_master, 36, 2))
                && _master.AsSpan(14, 4).SequenceEqual(start) && _master[20] == Math.Max((byte)2, retries) && _master[21] == retries
                && Answer(U32(_master, Answers)) && others && Zero(_master, 30, 2) && Zero(_master, 38, 2) && Zero(_master, 42, 4)
                && (U16(_master, Reserve) == 0 || Above(U16(_master, Reserve), U32(_master, Answers), 100)) && _master.AsSpan(52, 16).SequenceEqual(end) && Zero(_master, 74, 4);
        }
    }
}
