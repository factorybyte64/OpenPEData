using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

public sealed partial class S7CommConnection
{
    /// <summary>Most items one Read Var request carries.</summary>
    private const int MaxItemsPerRequest = 20;

    /// <summary>The current data of a data block, as many bytes as its head data gives, read with Read Var (in several
    /// requests when it is longer than a PDU). <see cref="OpenPEData.Projects.Step7.Step7Block.ValuesOf"/> lays them out
    /// along the declaration of the offline block.</summary>
    /// <exception cref="PlcConnectionException">The data block does not exist or cannot be read.</exception>
    public async Task<byte[]> ReadDataBlockAsync(int number, CancellationToken cancellationToken = default)
    {
        var info = await GetBlockInfoAsync("DB", number, cancellationToken).ConfigureAwait(false);
        if (info.Mc7Length == 0) return [];
        var v = (await ReadValuesAsync([$"DB{number}.DBB0:BYTES[{info.Mc7Length}]"], cancellationToken).ConfigureAwait(false))[0];
        if (v.Error is { } error) throw new PlcConnectionException($"S7comm: DB{number} not read: {error}", Host);
        return v.Bytes;
    }

    /// <summary>Watches values: reads the addresses every <paramref name="interval"/> (default 1 s) and yields all of
    /// them first and then whenever one value or error changes, until cancelled. Addresses as for
    /// <see cref="ReadValuesAsync"/>.</summary>
    public async IAsyncEnumerable<IReadOnlyList<S7CommValue>> WatchValuesAsync(IReadOnlyList<string> addresses,
        TimeSpan? interval = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var wait = interval ?? TimeSpan.FromSeconds(1);
        if (wait <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval), "the interval must be positive");
        IReadOnlyList<S7CommValue>? last = null;
        while (true)
        {
            var values = await ReadValuesAsync(addresses, cancellationToken).ConfigureAwait(false);
            if (last is null || values.Where((v, i) => v.Value != last[i].Value || v.Error != last[i].Error).Any())
            {
                last = values;
                yield return values;
            }
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads values by absolute address:<c>DB1.DBW4</c>, <c>DB1.DBX0.1</c>, <c>MW10</c>, <c>M1.0</c>,
    /// <c>EW2</c>/<c>IW2</c>, <c>AB0</c>/<c>QB0</c>, <c>PEW256</c>/<c>PIW256</c>, <c>T5</c>, <c>Z3</c>/<c>C3</c>; a
    /// <c>:TYPE</c> suffix formats the value (INT, DINT, REAL, S5TIME, TIME, DATE, TOD, DT, CHAR, STRING[n], WORD …; BYTES[n] reads n bytes as they are).
    /// The requests are packed and split to fit the PDU length. An address that cannot be read carries an error; the
    /// others are still read.</summary>
    public async Task<IReadOnlyList<S7CommValue>> ReadValuesAsync(IReadOnlyList<string> addresses,
        CancellationToken cancellationToken = default)
    {
        var results = new S7CommValue?[addresses.Count];
        var parsed = new S7Address?[addresses.Count];
        var buffers = new byte[addresses.Count][];
        var errors = new string?[addresses.Count];
        // pieces: (address index, offset, length)
        var pieces = new List<(int Index, int Offset, int Length)>();
        int maxPiece = Math.Max(2, (PduLength - 18) & ~1);
        for (int i = 0; i < addresses.Count; i++)
        {
            try
            {
                var a = S7Address.Parse(addresses[i]);
                parsed[i] = a;
                buffers[i] = new byte[a.Size];
                if (a.IsBit || a.Area is S7Area.Timer or S7Area.Counter)
                    pieces.Add((i, 0, a.Size));
                else
                    for (int o = 0; o < a.Size; o += maxPiece)
                        pieces.Add((i, o, Math.Min(maxPiece, a.Size - o)));
            }
            catch (FormatException e)
            {
                results[i] = new S7CommValue(addresses[i], null, [], e.Message);
            }
        }

        int next = 0;
        while (next < pieces.Count)
        {
            // pack as many pieces as fit into the request and the answer
            int count = 0, answer = 14;
            while (next + count < pieces.Count && count < MaxItemsPerRequest)
            {
                int need = 4 + pieces[next + count].Length + 1;
                if (12 + 12 * (count + 1) > PduLength || answer + need > PduLength) break;
                answer += need;
                count++;
            }
            if (count == 0) count = 1;
            var batch = pieces.GetRange(next, count);
            next += count;
            var param = new List<byte> { 0x04, (byte)batch.Count };
            foreach (var p in batch)
                param.AddRange(parsed[p.Index]!.Item(p.Offset, p.Length));
            var pdu = await ExchangeAsync(S7PduType.Job, param.ToArray(), [], cancellationToken).ConfigureAwait(false);
            var d = pdu.Data;
            int o = 0;
            for (int k = 0; k < batch.Count; k++)
            {
                var (index, offset, length) = batch[k];
                if (o + 4 > d.Length)
                {
                    errors[index] ??= "answer too short";
                    break;
                }
                byte rc = d[o], ts = d[o + 1];
                int len = S7Read.U16(d, o + 2);
                if (ts is 0x03 or 0x04 or 0x05) len = (len + 7) / 8;
                if (rc != 0xFF)
                {
                    errors[index] ??= S7Pdu.ReturnCodeText(rc);
                    o += 4;
                    continue;
                }
                if (o + 4 + len > d.Length) throw new InvalidDataException("S7comm: Read Var answer too short");
                d.AsSpan(o + 4, Math.Min(len, length)).CopyTo(buffers[index].AsSpan(offset));
                o += 4 + len;
                if (len % 2 == 1 && k < batch.Count - 1) o++;
            }
        }

        for (int i = 0; i < addresses.Count; i++)
        {
            if (results[i] is not null) continue;
            if (errors[i] is { } e)
            {
                results[i] = new S7CommValue(addresses[i], null, [], e);
                continue;
            }
            try
            {
                results[i] = new S7CommValue(addresses[i], S7Values.Format(parsed[i]!, buffers[i]), buffers[i], null);
            }
            catch (FormatException fe)
            {
                results[i] = new S7CommValue(addresses[i], null, buffers[i], fe.Message);
            }
        }
        return results.Select(r => r!).ToList();
    }
}
