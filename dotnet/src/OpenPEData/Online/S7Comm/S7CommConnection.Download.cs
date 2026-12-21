using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

/// <summary>Result of <see cref="S7CommConnection.DownloadBlockAsync"/>.</summary>
/// <param name="Block">The block in the CPU after the download (head data read back).</param>
/// <param name="Backup">The block as it was in the CPU before, in the load memory format; null when the CPU had no such block.</param>
public sealed record S7CommDownloadResult(S7CommBlockInfo Block, byte[]? Backup);

public sealed partial class S7CommConnection
{
    /// <summary>File name of a block in a download or PI service: <c>_0Ctttttf</c>-style without the underscore:
    /// '0', type code, five digits, file system ('P' passive, 'B' active).</summary>
    static byte[] BlockFile(string type, int number, char fileSystem)
    {
        if (number is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(number));
        return [0x30, TypeCode(type), .. Encoding.ASCII.GetBytes(number.ToString("D5", CultureInfo.InvariantCulture)), (byte)fileSystem];
    }

    /// <summary>Downloads one block (OB, FB, FC or DB in the load memory format, as <see cref="ReadBlockAsync"/> gives it
    /// or as a STEP 7 V5 project holds it) and activates it. The block in the CPU with the same number is uploaded first
    /// and returned as backup. Needs <see cref="S7CommOptions.AllowDownload"/>; the CPU must be in STOP unless
    /// <paramref name="inRun"/> confirms the download into a running CPU. A download that breaks off leaves the block in
    /// the CPU as it was: a block is only replaced once all of it arrived.</summary>
    /// <exception cref="PlcOperationNotAllowedException">The permission is missing, the CPU runs and <paramref name="inRun"/>
    /// is false, or the CPU is a fail-safe or H CPU.</exception>
    public Task<S7CommDownloadResult> DownloadBlockAsync(byte[] block, bool inRun = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        Require(S7CommCapabilities.Upload, "the download of blocks");
        var mc7 = Mc7Block.Parse(block);
        if (mc7.Type is not ("OB" or "FB" or "FC" or "DB"))
            throw new ArgumentException($"only OB, FB, FC and DB are downloaded, not {mc7.Type}", nameof(block));
        var target = mc7.Type + mc7.Number;
        return GuardedAsync("download", target, _options.AllowDownload, nameof(S7CommOptions.AllowDownload), async (state, ct) =>
        {
            if (state != "STOP" && !inRun)
                throw new PlcOperationNotAllowedException(
                    $"S7comm: the CPU is in {state}; a download needs STOP or the explicit confirmation to download into the running CPU.", Host);
            byte[]? backup = null;
            S7CommBlockInfo? old = null;
            if ((await GetBlocksAsync(false, ct).ConfigureAwait(false)).Any(b => b.Type == mc7.Type && b.Number == mc7.Number))
            {
                backup = await UploadAsync(mc7.Type, mc7.Number, ct).ConfigureAwait(false);
                old = Info(Mc7Block.Parse(backup));
            }
            await DownloadCoreAsync(mc7.Type, mc7.Number, block, mc7.Mc7Length, ct).ConfigureAwait(false);
            await PiBlockAsync("_INSE", mc7.Type, mc7.Number, 'P', ct).ConfigureAwait(false);
            var now = await GetBlockInfoAsync(mc7.Type, mc7.Number, ct).ConfigureAwait(false);
            return (new S7CommDownloadResult(now, backup), Stamp(old), Stamp(now));
        }, cancellationToken);
    }

    static string? Stamp(S7CommBlockInfo? i) => i is null
        ? null
        : $"code {i.CodeTimestamp:yyyy-MM-dd HH:mm:ss.fff}, interface {i.InterfaceTimestamp:yyyy-MM-dd HH:mm:ss.fff}, " +
          $"MC7 {i.Mc7Length} bytes, checksum 16#{i.Checksum:X4}";

    /// <summary>The order in which <see cref="DownloadBlocksAsync"/> loads blocks: called blocks before callers, data
    /// blocks after the function blocks they belong to, organization blocks last.</summary>
    static int DownloadRank(string type) => type switch { "FC" => 0, "FB" => 1, "DB" => 2, _ => 3 };

    /// <summary>Downloads several blocks in a consistent order (FC, FB, DB, OB; each type by number), as
    /// <see cref="DownloadBlockAsync"/> does for one. Stops at the first block that fails; the result lists the blocks
    /// downloaded until then.</summary>
    public async Task<IReadOnlyList<S7CommDownloadResult>> DownloadBlocksAsync(IEnumerable<byte[]> blocks, bool inRun = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var ordered = blocks.Select(b => (Bytes: b, Block: Mc7Block.Parse(b)))
            .OrderBy(b => DownloadRank(b.Block.Type)).ThenBy(b => b.Block.Number).ToList();
        var done = new List<S7CommDownloadResult>();
        foreach (var (bytes, _) in ordered)
            done.Add(await DownloadBlockAsync(bytes, inRun, cancellationToken).ConfigureAwait(false));
        return done;
    }

    /// <summary>Deletes a block (OB, FB, FC or DB) from the CPU; it is uploaded first and returned as backup. Needs
    /// <see cref="S7CommOptions.AllowDownload"/>, and STOP unless <paramref name="inRun"/> confirms it.</summary>
    public Task<byte[]> DeleteBlockAsync(string type, int number, bool inRun = false, CancellationToken cancellationToken = default)
    {
        type = (type ?? throw new ArgumentNullException(nameof(type))).ToUpperInvariant();
        if (type is not ("OB" or "FB" or "FC" or "DB")) throw new ArgumentException("only OB, FB, FC and DB are deleted", nameof(type));
        Require(S7CommCapabilities.Upload, "deleting blocks");
        return GuardedAsync<byte[]>("delete", type + number, _options.AllowDownload, nameof(S7CommOptions.AllowDownload), async (state, ct) =>
        {
            if (state != "STOP" && !inRun)
                throw new PlcOperationNotAllowedException(
                    $"S7comm: the CPU is in {state}; deleting a block needs STOP or the explicit confirmation to delete in the running CPU.", Host);
            var backup = await UploadAsync(type, number, ct).ConfigureAwait(false);
            await PiBlockAsync("_DELE", type, number, 'B', ct).ConfigureAwait(false);
            return (backup, Stamp(Info(Mc7Block.Parse(backup))), null);
        }, cancellationToken);
    }

    /// <summary>Compresses the memory of the CPU (closes the gaps that deleted and reloaded blocks leave). Needs
    /// <see cref="S7CommOptions.AllowDownload"/>.</summary>
    public Task CompressMemoryAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Upload, "compressing the memory");
        return GuardedAsync<bool>("compress", "CPU", _options.AllowDownload, nameof(S7CommOptions.AllowDownload), async (_, ct) =>
        {
            await PiServiceAsync("_GARB", [], ct).ConfigureAwait(false);
            return (true, null, null);
        }, cancellationToken);
    }

    /// <summary>Copies the program from RAM to ROM (the memory card, where the CPU has one). Needs
    /// <see cref="S7CommOptions.AllowDownload"/>.</summary>
    public Task CopyRamToRomAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Upload, "copying RAM to ROM");
        return GuardedAsync<bool>("ram-to-rom", "CPU", _options.AllowDownload, nameof(S7CommOptions.AllowDownload), async (_, ct) =>
        {
            await PiServiceAsync("_MODU", [(byte)'E', (byte)'P'], ct).ConfigureAwait(false);
            return (true, null, null);
        }, cancellationToken);
    }

    private Task PiBlockAsync(string service, string type, int number, char fileSystem, CancellationToken ct)
        => PiServiceAsync(service, [0x01, 0x00, .. BlockFile(type, number, fileSystem)], ct);

    /// <summary>Request download, then the CPU fetches the block part by part (jobs 16#1B the client answers) and ends with
    /// 16#1C. The connection is held for the whole exchange.</summary>
    private async Task DownloadCoreAsync(string type, int number, byte[] block, int mc7Length, CancellationToken ct)
    {
        var file = BlockFile(type, number, 'P');
        var lengths = Encoding.ASCII.GetBytes("1" + block.Length.ToString("D6", CultureInfo.InvariantCulture) +
                                              mc7Length.ToString("D6", CultureInfo.InvariantCulture));
        byte[] request = [0x1A, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x09, 0x5F, .. file, (byte)lengths.Length, .. lengths];
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeout + _timeout);
            try
            {
                var job = new S7Pdu { Type = S7PduType.Job, Reference = ++_reference, Parameter = request };
                var answer = S7Pdu.Decode(await _channel.ExchangeAsync(job.Encode(), cts.Token).ConfigureAwait(false));
                if (answer.ErrorClass != 0 || answer.ErrorCode != 0)
                    throw Error(answer.ErrorClass << 8 | answer.ErrorCode,
                        "download of " + type + number + " refused: " + S7Pdu.HeaderErrorText(answer.ErrorClass, answer.ErrorCode));
                int chunk = Math.Max(16, PduLength - 18);
                int sent = 0;
                while (true)
                {
                    var cpu = S7Pdu.Decode(await _channel.ReceiveAsync(cts.Token).ConfigureAwait(false));
                    if (cpu.Type != S7PduType.Job || cpu.Parameter.Length == 0)
                        continue;
                    if (cpu.Parameter[0] == 0x1B)
                    {
                        int n = Math.Min(chunk, block.Length - sent);
                        var data = new byte[4 + n];
                        data[0] = (byte)(n >> 8);
                        data[1] = (byte)n;
                        data[3] = 0xFB;
                        block.AsSpan(sent, n).CopyTo(data.AsSpan(4));
                        sent += n;
                        var reply = new S7Pdu
                        {
                            Type = S7PduType.AckData, Reference = cpu.Reference,
                            Parameter = [0x1B, sent < block.Length ? (byte)0x01 : (byte)0x00], Data = data,
                        };
                        await _channel.SendAsync(reply.Encode(), cts.Token).ConfigureAwait(false);
                    }
                    else if (cpu.Parameter[0] == 0x1C)
                    {
                        var reply = new S7Pdu { Type = S7PduType.AckData, Reference = cpu.Reference, Parameter = [0x1C] };
                        await _channel.SendAsync(reply.Encode(), cts.Token).ConfigureAwait(false);
                        if (sent < block.Length)
                            throw new PlcConnectionException($"S7comm: the CPU ended the download of {type}{number} after {sent} of {block.Length} bytes", Host);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new PlcConnectionException($"S7comm: the download of {type}{number} did not end in time", Host);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
