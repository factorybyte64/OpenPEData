using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

/// <summary>Registers a block status reports besides the status word.</summary>
[Flags]
public enum S7CommStatusRegisters
{
    /// <summary>Only the status word.</summary>
    None = 0,

    /// <summary>Accumulator 1 and 2.</summary>
    Accumulators = 1,

    /// <summary>Address register 1.</summary>
    AddressRegister1 = 2,

    /// <summary>Address register 2.</summary>
    AddressRegister2 = 4,
}

/// <summary>State after one statement of a monitored block: MC7 address of the statement, status word and the
/// registers asked for (null when not asked for).</summary>
public sealed record S7CommStatusLine(int Address, int StatusWord, uint? Accumulator1, uint? Accumulator2,
    uint? AddressRegister1, uint? AddressRegister2)
{
    /// <summary>Result of logic operation (RLO, status word bit 1).</summary>
    public bool Rlo => (StatusWord & 0x02) != 0;

    /// <summary>Status bit (STA, status word bit 2).</summary>
    public bool Sta => (StatusWord & 0x04) != 0;

    /// <summary>Address, RLO, STA, status word and the registers, for example <c>0004 RLO 1 STA 1 STW 16#0086 ACCU1 16#00000002</c>.</summary>
    public override string ToString()
    {
        var s = string.Create(CultureInfo.InvariantCulture,
            $"{Address:X4} RLO {(Rlo ? 1 : 0)} STA {(Sta ? 1 : 0)} STW 16#{StatusWord:X4}");
        if (Accumulator1 is { } a1) s += $" ACCU1 16#{a1:X8} ACCU2 16#{Accumulator2 ?? 0:X8}";
        if (AddressRegister1 is { } ar1) s += $" AR1 16#{ar1:X8}";
        if (AddressRegister2 is { } ar2) s += $" AR2 16#{ar2:X8}";
        return s;
    }
}

/// <summary>One cycle of a block status: the state before the first monitored statement and one line for every
/// statement that ran, in the order it ran. Statements that did not run in that cycle have no line.</summary>
public sealed record S7CommBlockStatus(string Type, int Number, S7CommStatusLine? Before, IReadOnlyList<S7CommStatusLine> Lines);

/// <summary>Call environment of a block status ("Call Environment" in the STL editor): only the runs of the block in
/// this environment are monitored. Either the call path or the open data blocks are given.</summary>
public sealed record S7CommCallEnvironment
{
    /// <summary>The blocks the monitored block is called from, the direct caller first, for example <c>FC123</c>,
    /// <c>FB10</c>, <c>OB1</c> (OB, FB or FC).</summary>
    public IReadOnlyList<string> CallPath { get; init; } = [];

    /// <summary>The data block open while the block runs (DB register), or null for any.</summary>
    public int? DataBlock { get; init; }

    /// <summary>The instance data block open while the block runs (DI register), or null for any.</summary>
    public int? InstanceDataBlock { get; init; }

    /// <summary>The environment as the parameter of a status job: kind 0 and the callers, or kind 2 and the open data blocks.</summary>
    internal byte[] Encode()
    {
        bool path = CallPath.Count > 0, blocks = DataBlock is not null || InstanceDataBlock is not null;
        if (path == blocks)
            throw new ArgumentException("a call environment gives either the call path or the open data blocks");
        if (blocks)
        {
            var b = new byte[8];
            b[1] = 2;
            if (DataBlock is { } db) { b[2] = 0x0A; BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), Number(db, "data block")); }
            if (InstanceDataBlock is { } di) { b[3] = 0x0A; BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), Number(di, "instance data block")); }
            return b;
        }
        var p = new byte[4 + 4 * CallPath.Count];
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)CallPath.Count);
        for (int i = 0; i < CallPath.Count; i++)
        {
            var name = CallPath[i]?.Trim().ToUpperInvariant() ?? "";
            int digits = 0;
            while (digits < name.Length && !char.IsAsciiDigit(name[digits])) digits++;
            byte code = name[..digits].TrimEnd() switch
            {
                "OB" => 0x08,
                "FC" => 0x0C,
                "FB" => 0x0E,
                _ => throw new ArgumentException($"\"{CallPath[i]}\" is no OB, FB or FC", nameof(CallPath)),
            };
            if (!int.TryParse(name.AsSpan(digits), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                throw new ArgumentException($"\"{CallPath[i]}\" has no block number", nameof(CallPath));
            p[4 + 4 * i + 1] = code;
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(4 + 4 * i + 2), Number(number, "block"));
        }
        return p;
    }

    private static ushort Number(int n, string what) =>
        n is >= 0 and <= ushort.MaxValue ? (ushort)n : throw new ArgumentOutOfRangeException(nameof(n), $"no {what} number: {n}");

    /// <summary>The environment as STEP 7 names it, for example <c>call path FC123, FB10</c> or <c>DI 2</c>.</summary>
    public override string ToString() => CallPath.Count > 0
        ? "call path " + string.Join(", ", CallPath)
        : string.Join(", ", new[]
        {
            DataBlock is { } db ? "DB " + db.ToString(CultureInfo.InvariantCulture) : null,
            InstanceDataBlock is { } di ? "DI " + di.ToString(CultureInfo.InvariantCulture) : null,
        }.OfType<string>());
}

/// <summary>Whether the program status of a block is possible (<see cref="S7CommConnection.AssessBlockMonitoringAsync"/>):
/// the reason when not, the number of status jobs the block needs one after the other, the statements covered, and the
/// operating state, protection level and OB 1 cycle time of the CPU at the time of the check (null when not known).</summary>
public sealed record S7CommMonitorAssessment(string Type, int Number, bool Possible, string? Reason, int Parts, int Statements,
    string? OperatingState, int? ProtectionLevel, int? CycleTimeMs)
{
    /// <summary>For example <c>FB1: possible, 1 status job for 34 statements, RUN, cycle 3 ms</c>.</summary>
    public override string ToString()
    {
        var s = string.Create(CultureInfo.InvariantCulture, $"{Type}{Number}: ") + (Possible
            ? string.Create(CultureInfo.InvariantCulture, $"possible, {Parts} status job{(Parts == 1 ? "" : "s")} for {Statements} statements")
            : "not possible, " + Reason);
        if (!string.IsNullOrEmpty(OperatingState)) s += ", " + OperatingState;
        if (CycleTimeMs is { } c) s += string.Create(CultureInfo.InvariantCulture, $", cycle {c} ms");
        return s;
    }
}
public sealed partial class S7CommConnection
{
    /// <summary>Monitors a code block (program status, as "Monitor" in the STL editor): yields the state after each
    /// statement that ran in a cycle, once per <paramref name="interval"/> (default 200 ms), until cancelled. The
    /// statements from <paramref name="startAddress"/> to <paramref name="endAddress"/> (MC7 byte addresses, default the
    /// whole block) are monitored. The CPU runs one status job at a time and the lines of one job must fit into one PDU;
    /// a range that is too long for one job is monitored in parts, one after the other, and their lines are put together.
    /// Statements the CPU gives no status for are left out. While the block is not executed, a status without lines is
    /// yielded about once a second. The CPU collects the values in its cycle, which makes the cycle longer; the interval
    /// limits how often a job is read and restarted (on S7-PLCSIM V5.4 no change of the cycle time could be measured).</summary>
    /// <param name="type">OB, FB or FC.</param>
    /// <param name="environment">Only the runs of the block in this call environment, or null for every run.</param>
    /// <exception cref="PlcConnectionException">The block does not exist or the CPU refuses the job.</exception>
    public async IAsyncEnumerable<S7CommBlockStatus> MonitorBlockAsync(string type, int number, int startAddress = 0,
        int? endAddress = null, S7CommStatusRegisters registers = S7CommStatusRegisters.Accumulators, TimeSpan? interval = null,
        S7CommCallEnvironment? environment = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Blocks, "block status");
        ArgumentNullException.ThrowIfNull(type);
        type = type.ToUpperInvariant();
        byte code = type switch
        {
            "OB" => 0x08,
            "FC" => 0x0C,
            "FB" => 0x0E,
            _ => throw new ArgumentException("only OB, FB and FC can be monitored", nameof(type)),
        };
        var wait = interval ?? TimeSpan.FromMilliseconds(200);
        if (wait < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval), "the interval must not be negative");
        var condition = environment?.Encode();
        var block = await ReadBlockAsync(type, number, cancellationToken).ConfigureAwait(false);
        int length = block.Code.Length & ~1;
        int end = endAddress ?? length - 2;
        if (startAddress < 0 || (startAddress & 1) != 0 || startAddress >= length)
            throw new ArgumentOutOfRangeException(nameof(startAddress), $"{type}{number} has {length} bytes of code");
        if (end < startAddress || end >= length)
            throw new ArgumentOutOfRangeException(nameof(endAddress), $"{type}{number} has {length} bytes of code");
        // the statements of the range; a job starts at a statement and asks only for the states after statements
        var statements = new List<int>();
        var offsets = block.Decode().Select(s => s.Offset).ToList();
        foreach (int a in offsets)
            if (a >= startAddress && a <= end) statements.Add(a);
        if (statements.Count == 0 || statements[0] != startAddress)
            throw new ArgumentOutOfRangeException(nameof(startAddress), $"no statement of {type}{number} starts at {startAddress}");
        // the CPU reports the statements before the end address of a job: the end is the statement after the range
        end = offsets.FirstOrDefault(a => a > statements[^1], length - 2);

        var running = new List<byte>();
        try
        {
            var parts = await StatusPartsAsync(type, code, number, statements, end, length, registers, condition, running, cancellationToken)
                .ConfigureAwait(false);

            var idle = TimeSpan.FromSeconds(1);
            if (running.Count == 1)
            {
                // one job for the whole range: it stays and is triggered once per cycle
                byte job = running[0];
                bool armed = false;
                while (true)
                {
                    if (!armed) await StatusRequestAsync(0x0E, [0x01, job], cancellationToken).ConfigureAwait(false);
                    armed = true;
                    var push = await NextPushAsync(job, idle, cancellationToken).ConfigureAwait(false);
                    if (push is null)
                    {
                        yield return new S7CommBlockStatus(type, number, null, []);
                        continue;
                    }
                    armed = false;
                    var (before, lines) = ParseBlockStatus(push, registers);
                    yield return new S7CommBlockStatus(type, number, before, lines);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                }
            }
            while (true)
            {
                // several parts: one job after the other in each cycle
                S7CommStatusLine? first = null;
                var all = new List<S7CommStatusLine>();
                for (int i = 0; i < parts.Count; i++)
                {
                    int partEnd = i + 1 < parts.Count ? parts[i + 1][0] : end;
                    byte job = (byte)(await StartStatusJobAsync(BlockStatusJob(code, number, parts[i], partEnd, length, registers, condition), cancellationToken, known: true)
                        .ConfigureAwait(false) ?? throw new PlcConnectionException($"S7comm: the CPU refuses the status of {type}{number}", Host));
                    running.Add(job);
                    await StatusRequestAsync(0x0E, [0x01, job], cancellationToken).ConfigureAwait(false);
                    var push = await NextPushAsync(job, idle, cancellationToken).ConfigureAwait(false);
                    running.Remove(job);
                    await StopStatusJobAsync(job).ConfigureAwait(false);
                    if (push is null) continue;
                    var (before, lines) = ParseBlockStatus(push, registers);
                    if (i == 0) first = before;
                    all.AddRange(lines);
                }
                yield return new S7CommBlockStatus(type, number, first, all);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var job in running) await StopStatusJobAsync(job).ConfigureAwait(false);
        }
    }

    /// <summary>Parts of a range the CPU accepts as status jobs: a part too long for one job is halved. Each part is
    /// started once to try it; when the whole range fits into one job, that job is left running and put into
    /// <paramref name="running"/>, else every job is stopped again.</summary>
    private async Task<List<List<int>>> StatusPartsAsync(string type, byte code, int number, List<int> statements, int end,
        int length, S7CommStatusRegisters registers, byte[]? condition, List<byte> running, CancellationToken ct)
    {
        var parts = new List<List<int>> { statements };
        int tries = 0;
        for (int i = 0; i < parts.Count;)
        {
            var part = parts[i];
            // every refused start costs the CPU a job; S7-PLCSIM stops answering after many of them
            if (++tries > MaxStatusTries)
                throw new PlcConnectionException($"S7comm: the CPU does not take the status of all of {type}{number}; monitor a smaller range", Host);
            int partEnd = i + 1 < parts.Count ? parts[i + 1][0] : end;
            // a job whose request or answer does not fit into one PDU (header, parameters, data header) is not sent at all
            var request = BlockStatusJob(code, number, part, partEnd, length, registers, condition);
            int answer = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(4 + 6));
            int? job = Math.Max(request.Length, answer) + 26 > PduLength
                ? null
                : await StartStatusJobAsync(request, ct, refusal: part.Count > 1 || parts.Count > 1).ConfigureAwait(false);
            if (job is { } j and not Refused)
            {
                if (i == 0 && parts.Count == 1) running.Add((byte)j);
                else await StopStatusJobAsync((byte)j).ConfigureAwait(false);
                i++;
                continue;
            }
            if (part.Count > 1)
            {
                // too long, or the CPU refuses one of its statements: halved until the parts are taken
                parts[i] = part.GetRange(0, part.Count / 2);
                parts.Insert(i + 1, part.GetRange(part.Count / 2, part.Count - part.Count / 2));
                continue;
            }
            // a single statement the CPU gives no status for: it is left out and has no line
            parts.RemoveAt(i);
            if (parts.Count == 0) throw new PlcConnectionException($"S7comm: the CPU refuses the status of {type}{number}", Host);
        }
        return parts;
    }

    /// <summary>Whether the program status of a code block is possible, as STEP 7 checks it before monitoring: the block
    /// is in the CPU and not know-how protected, the protection level allows reading, and the CPU takes the status job
    /// (it runs one status job at a time, so a job of another programming device blocks it). The job is started once and
    /// stopped again; nothing in the CPU is changed. The cycle time of OB 1 is read for comparison with the cycle time
    /// while monitoring: each status job lengthens the cycles in which the block runs, the more the more statements it
    /// covers, and a block monitored in parts costs one job after the other.</summary>
    /// <param name="type">OB, FB or FC.</param>
    public async Task<S7CommMonitorAssessment> AssessBlockMonitoringAsync(string type, int number,
        S7CommStatusRegisters registers = S7CommStatusRegisters.Accumulators, CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Blocks, "block status");
        ArgumentNullException.ThrowIfNull(type);
        type = type.ToUpperInvariant();
        byte code = type switch
        {
            "OB" => 0x08,
            "FC" => 0x0C,
            "FB" => 0x0E,
            _ => throw new ArgumentException("only OB, FB and FC can be monitored", nameof(type)),
        };
        string? state = null;
        int? protection = null, cycle = null;
        try
        {
            var status = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
            state = status.OperatingState;
            protection = status.ProtectionLevel;
            cycle = status.CycleTimeMs;
        }
        catch (PlcOperationNotSupportedException)
        {
            // a connection without the status of the CPU: the job itself tells
        }
        S7CommMonitorAssessment Result(bool possible, string? reason, int parts = 0, int statements = 0) =>
            new(type, number, possible, reason, parts, statements, state, protection, cycle);

        Mc7Block block;
        try
        {
            block = await ReadBlockAsync(type, number, cancellationToken).ConfigureAwait(false);
        }
        catch (PlcConnectionException e)
        {
            return Result(false, $"{type}{number} cannot be read from the CPU: {e.Message}");
        }
        if (block.IsKnowHowProtected) return Result(false, $"{type}{number} is know-how protected");
        int length = block.Code.Length & ~1;
        var offsets = block.Decode().Select(s => s.Offset).Where(o => o < length).ToList();
        if (offsets.Count == 0) return Result(false, $"{type}{number} has no statements");
        var running = new List<byte>();
        try
        {
            var parts = await StatusPartsAsync(type, code, number, offsets, length - 2, length, registers, null, running, cancellationToken)
                .ConfigureAwait(false);
            return Result(true, null, parts.Count, offsets.Count);
        }
        catch (PlcConnectionException e)
        {
            return Result(false, "status job refused: " + (e.Message.StartsWith("S7comm: ", StringComparison.Ordinal) ? e.Message[8..] : e.Message));
        }
        finally
        {
            foreach (var job in running) await StopStatusJobAsync(job).ConfigureAwait(false);
        }
    }

    /// <summary>The block status push of a job, or null when none arrives within the time given (the block is not executed).</summary>
    private async Task<byte[]?> NextPushAsync(byte job, TimeSpan wait, CancellationToken ct)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            var push = await ReceivePushAsync(left, ct).ConfigureAwait(false);
            if (push is null) return null;
            if (push.Parameter.Length >= 8 && push.Parameter[7] == job) return S7UserData.Parse(push).Payload;
        }
    }

    /// <summary>Test function data of a block status job, as STEP 7 sends it: parameter part (block, range, size of the
    /// answer) and the register mask, one word for every code word from the start address to the last statement asked
    /// for. Word (a - start) / 2 + 1 asks for the state after the statement at address a, word 0 for the state before the
    /// range; only the words of the statements before <paramref name="end"/> are set. The end address is the statement
    /// after the last one asked for: the CPU reports the statements before it. A call environment follows the
    /// parameter part and is marked in it.</summary>
    internal static byte[] BlockStatusJob(byte blockCode, int number, IReadOnlyList<int> statements, int end, int length,
        S7CommStatusRegisters registers, byte[]? environment = null)
    {
        int start = statements[0];
        int last = start, count = 0;
        foreach (int a in statements)
            if (a < end && a < length - 2) { last = Math.Max(last, a); count++; }
        int words = (last - start) / 2 + 2;
        int line = 4 + (registers.HasFlag(S7CommStatusRegisters.Accumulators) ? 8 : 0) +
                   (registers.HasFlag(S7CommStatusRegisters.AddressRegister1) ? 4 : 0) +
                   (registers.HasFlag(S7CommStatusRegisters.AddressRegister2) ? 4 : 0);
        int head = 28 + (environment?.Length ?? 0);
        var d = new byte[4 + head + words * 2];
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(0), (ushort)head);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(2), (ushort)(words * 2));
        var p = d.AsSpan(4);
        BinaryPrimitives.WriteUInt16BigEndian(p[2..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(p[6..], (ushort)((count + 1) * line + 8));
        for (int i = 8; i <= 16; i += 2) BinaryPrimitives.WriteUInt16BigEndian(p[i..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(p[18..], (ushort)(environment is null ? 0x0600 : 0x0601));
        BinaryPrimitives.WriteUInt16BigEndian(p[20..], blockCode);
        BinaryPrimitives.WriteUInt16BigEndian(p[22..], (ushort)number);
        BinaryPrimitives.WriteUInt16BigEndian(p[24..], (ushort)start);
        BinaryPrimitives.WriteUInt16BigEndian(p[26..], (ushort)Math.Min(end, length - 2));
        environment?.CopyTo(p[28..]);
        int mask = 4 + head;
        ushort flags = (ushort)(0x8000 | (int)registers & 0x07);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(mask), flags);
        foreach (int a in statements)
            if (a <= last) BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(mask + ((a - start) / 2 + 1) * 2), flags);
        return d;
    }
    /// <summary>Lines of a block status push: header length, data length, header, then per line address, status word and
    /// the registers in the order accumulators (8 bytes), AR1 (4), AR2 (4). The first line is the state before the range.</summary>
    internal static (S7CommStatusLine? Before, IReadOnlyList<S7CommStatusLine> Lines) ParseBlockStatus(byte[] p,
        S7CommStatusRegisters registers)
    {
        var lines = new List<S7CommStatusLine>();
        if (p.Length < 4) return (null, lines);
        int o = 4 + S7Read.U16(p, 0), end = Math.Min(p.Length, o + S7Read.U16(p, 2));
        bool accus = registers.HasFlag(S7CommStatusRegisters.Accumulators);
        bool ar1 = registers.HasFlag(S7CommStatusRegisters.AddressRegister1);
        bool ar2 = registers.HasFlag(S7CommStatusRegisters.AddressRegister2);
        int size = 4 + (accus ? 8 : 0) + (ar1 ? 4 : 0) + (ar2 ? 4 : 0);
        for (; o + size <= end; o += size)
        {
            int at = o + 4;
            uint? a1 = null, a2 = null, r1 = null, r2 = null;
            if (accus) { a1 = S7Read.U32(p, at); a2 = S7Read.U32(p, at + 4); at += 8; }
            if (ar1) { r1 = S7Read.U32(p, at); at += 4; }
            if (ar2) r2 = S7Read.U32(p, at);
            lines.Add(new S7CommStatusLine(S7Read.U16(p, o), S7Read.U16(p, o + 2), a1, a2, r1, r2));
        }
        if (lines.Count == 0) return (null, lines);
        return (lines[0], lines.GetRange(1, lines.Count - 1));
    }

    /// <summary>Returned by <see cref="StartStatusJobAsync"/> when the CPU refuses a job (16#D061), for example one
    /// that asks for the state after a block end.</summary>
    private const int Refused = -1;

    /// <summary>Most status jobs tried to split a range into parts the CPU takes.</summary>
    private const int MaxStatusTries = 12;

    /// <summary>When the last status job of this connection was stopped.</summary>
    private DateTime _statusStopped = DateTime.MinValue;

    /// <summary>Starts a status job; the job number, or null when the CPU refuses it as too long (16#D032). Until a
    /// stopped job has ended in the CPU, which takes up to a few cycles, the CPU answers a new start with 16#D061 or
    /// 16#D032: the start is repeated, for at least two seconds after the last stop; a job of a size the CPU took before
    /// (<paramref name="known"/>) is never taken as too long. A job the CPU refuses with 16#D061 gives
    /// <see cref="Refused"/> at once when <paramref name="refusal"/> is set, else an exception.</summary>
    private async Task<int?> StartStatusJobAsync(byte[] job, CancellationToken ct, bool known = false, bool refusal = false)
    {
        var settle = _statusStopped + TimeSpan.FromSeconds(2);
        // a start right after a stop is refused; S7-PLCSIM stops answering when a refused start is repeated
        var quiet = _statusStopped + TimeSpan.FromMilliseconds(300) - DateTime.UtcNow;
        if (quiet > TimeSpan.Zero) await Task.Delay(quiet, ct).ConfigureAwait(false);
        for (int attempt = 1; ; attempt++)
        {
            var answer = await StatusExchangeAsync(0x01, job, ct, busy: true).ConfigureAwait(false);
            if (answer.ErrorCode == 0) return answer.Sequence;
            if (answer.ErrorCode == 0xD061 && refusal) return Refused;
            bool settling = DateTime.UtcNow < settle;
            if (attempt >= 10 && !settling)
            {
                if (answer.ErrorCode == 0xD032) return null;
                throw Error(answer.ErrorCode, S7Pdu.HeaderErrorText((byte)(answer.ErrorCode >> 8), (byte)answer.ErrorCode));
            }
            if (answer.ErrorCode == 0xD032 && !known && !settling && attempt >= 3) return null;
            await Task.Delay(Math.Min(20 * attempt, 200), ct).ConfigureAwait(false);
        }
    }

    private async Task StopStatusJobAsync(byte job)
    {
        try
        {
            await StatusRequestAsync(0x0F, [0x00, 0x01, 0x01, job], CancellationToken.None).ConfigureAwait(false);
            _statusStopped = DateTime.UtcNow;
        }
        catch (PlcConnectionException)
        {
            // The connection is gone or the job ended; the CPU ends a job of a closed connection itself.
        }
    }

    /// <summary>Trigger (0x0E) and stop (0x0F) of a running job: 20 bytes of parameters, then the job reference.</summary>
    private async Task StatusRequestAsync(byte subfunction, byte[] reference, CancellationToken ct)
    {
        var d = new byte[4 + 20 + reference.Length];
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(0), 20);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(2), (ushort)reference.Length);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(8), 1);
        for (int i = 14; i <= 20; i += 2) BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(i), 1);
        reference.CopyTo(d.AsSpan(24));
        await StatusExchangeAsync(subfunction, d, ct).ConfigureAwait(false);
    }

    /// <summary>Test function request with the 8-byte parameter head the CPU expects for jobs; it answers with return
    /// code 16#0A and no data on success.</summary>
    private async Task<S7UserData> StatusExchangeAsync(byte subfunction, byte[] payload, CancellationToken ct, bool busy = false)
    {
        byte[] param = [0x00, 0x01, 0x12, 0x08, 0x12, 0x40 | S7UserData.GroupProgrammer, subfunction, 0, 0, 0, 0, 0];
        var data = new byte[4 + payload.Length];
        data[0] = 0xFF;
        data[1] = 0x09;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)payload.Length);
        payload.CopyTo(data.AsSpan(4));
        var answer = S7UserData.Parse(await ExchangeAsync(S7PduType.UserData, param, data, ct).ConfigureAwait(false));
        if (busy && answer.ErrorCode is 0xD032 or 0xD061) return answer;
        if (answer.ErrorCode != 0)
            throw Error(answer.ErrorCode, S7Pdu.HeaderErrorText((byte)(answer.ErrorCode >> 8), (byte)answer.ErrorCode));
        if (answer.ReturnCode is not (0x0A or 0xFF))
            throw new PlcConnectionException("S7comm: " + S7Pdu.ReturnCodeText(answer.ReturnCode), Host);
        return answer;
    }
}
