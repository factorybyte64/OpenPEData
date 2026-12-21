using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

/// <summary>A block in the CPU as the block list names it.</summary>
/// <param name="Type">OB, FB, FC, DB, SDB, SFC or SFB.</param>
/// <param name="Number">Block number.</param>
/// <param name="Language">Language (STL, LAD, FBD, SCL, DB, GRAPH, SDB …).</param>
public sealed record S7CommBlock(string Type, int Number, string Language);

/// <summary>Head data of a block in the CPU, without its code.</summary>
public sealed record S7CommBlockInfo(string Type, int Number, string Language, string Name, string Family, string Author,
    string Version, int LoadLength, int Mc7Length, int LocalDataLength, DateTime? CodeTimestamp,
    DateTime? InterfaceTimestamp, int Checksum, bool IsKnowHowProtected)
{
    /// <summary>What an online/offline comparison looks at (<see cref="OpenPEData.Blocks.Mc7.Mc7Compare"/>).</summary>
    public OpenPEData.Blocks.Mc7.Mc7BlockStamp ToStamp() => new(Type, Number, CodeTimestamp, InterfaceTimestamp, Mc7Length, Checksum);
}

/// <summary>Result of <see cref="S7CommConnection.UploadProgramAsync"/>.</summary>
/// <param name="Folder">Folder the files were written to.</param>
/// <param name="Blocks">Blocks written (one .mc7 file each, and an .awl file for code blocks).</param>
/// <param name="Problems">Blocks that could not be read, with the reason.</param>
public sealed record S7CommUploadResult(string Folder, IReadOnlyList<S7CommBlockInfo> Blocks, IReadOnlyList<string> Problems);

public sealed partial class S7CommConnection
{
    static readonly (string Type, byte Code)[] BlockTypes =
        [("OB", 0x38), ("DB", 0x41), ("SDB", 0x42), ("FC", 0x43), ("SFC", 0x44), ("FB", 0x45), ("SFB", 0x46)];

    static byte TypeCode(string type) =>
        BlockTypes.FirstOrDefault(t => string.Equals(t.Type, type, StringComparison.OrdinalIgnoreCase)) is { Code: > 0 } t
            ? t.Code
            : throw new ArgumentException("unknown block type: " + type, nameof(type));

    static string TypeOf(byte code) => BlockTypes.FirstOrDefault(t => t.Code == code).Type ?? "0x" + code.ToString("X2");

    /// <summary>Number of blocks per type (OB, FB, FC, DB, SDB, SFC, SFB).</summary>
    internal async Task<IReadOnlyDictionary<string, int>> GetBlockCountsAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Blocks, "the block list");
        var p = await UserDataAsync(S7UserData.GroupBlocks, 0x01, [], cancellationToken).ConfigureAwait(false);
        var counts = new Dictionary<string, int>();
        for (int o = 0; o + 4 <= p.Length; o += 4)
            counts[TypeOf(p[o + 1])] = S7Read.U16(p, o + 2);
        return counts;
    }

    /// <summary>The blocks in the CPU, sorted by type and number. System blocks (SFC, SFB) only with
    /// <paramref name="includeSystemBlocks"/>.</summary>
    public async Task<IReadOnlyList<S7CommBlock>> GetBlocksAsync(bool includeSystemBlocks = false,
        CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Blocks, "the block list");
        var counts = await GetBlockCountsAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<S7CommBlock>();
        foreach (var (type, code) in BlockTypes)
        {
            if (!includeSystemBlocks && type is "SFC" or "SFB") continue;
            if (!counts.TryGetValue(type, out var n) || n == 0) continue;
            var p = await UserDataAsync(S7UserData.GroupBlocks, 0x02, [0x30, code], cancellationToken).ConfigureAwait(false);
            for (int o = 0; o + 4 <= p.Length; o += 4)
                list.Add(new S7CommBlock(type, S7Read.U16(p, o), type == "SDB" ? "SDB" : Mc7Block.LanguageName(p[o + 3])));
        }
        return list.OrderBy(b => Array.FindIndex(BlockTypes, t => t.Type == b.Type)).ThenBy(b => b.Number).ToList();
    }

    static byte[] BlockAddress(string type, int number)
    {
        if (number is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(number));
        var digits = number.ToString("D5", CultureInfo.InvariantCulture);
        return [0x30, TypeCode(type), .. Encoding.ASCII.GetBytes(digits), 0x41];
    }

    /// <summary>The comparison stamps of the OB, FB, FC, DB and SDB in the CPU (head data of each block), for
    /// <see cref="OpenPEData.Blocks.Mc7.Mc7Compare.Compare"/>.</summary>
    public async Task<IReadOnlyList<OpenPEData.Blocks.Mc7.Mc7BlockStamp>> GetBlockStampsAsync(CancellationToken cancellationToken = default)
    {
        var stamps = new List<OpenPEData.Blocks.Mc7.Mc7BlockStamp>();
        foreach (var b in await GetBlocksAsync(false, cancellationToken).ConfigureAwait(false))
            if (b.Type is "OB" or "FB" or "FC" or "DB" or "SDB")
                stamps.Add((await GetBlockInfoAsync(b.Type, b.Number, cancellationToken).ConfigureAwait(false)).ToStamp());
        return stamps;
    }

    /// <summary>Head data of one block: language, lengths, time stamps, name, family, author, version, checksum.</summary>
    /// <exception cref="PlcConnectionException">The block does not exist.</exception>
    public async Task<S7CommBlockInfo> GetBlockInfoAsync(string type, int number, CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Blocks, "block information");
        var p = await UserDataAsync(S7UserData.GroupBlocks, 0x03, BlockAddress(type, number), cancellationToken).ConfigureAwait(false);
        int at = Array.IndexOf(p, (byte)0x70);
        if (at < 0 || at + 72 > p.Length || p[at + 1] != 0x70)
            throw new PlcConnectionException("S7comm: block information has an unknown format", Host);
        // header (36 bytes) and footer (36 bytes) as in the load memory
        return Info(Mc7Block.Head(p.AsSpan(at, 36), p.AsSpan(at + 36, 36)));
    }

    static S7CommBlockInfo Info(Mc7Block b) => new(b.Type, b.Number, b.Language, b.Name, b.Family, b.Author, b.Version,
        b.LoadLength, b.Mc7Length, b.LocalDataLength, b.CodeTimestamp, b.InterfaceTimestamp, b.Checksum, b.IsKnowHowProtected);

    /// <summary>Uploads one block from the CPU in the load memory format. Know-how protected blocks come with their code
    /// as the CPU returns it; <see cref="Mc7Block.Decode"/> gives no statements for them.</summary>
    /// <exception cref="PlcConnectionException">The block does not exist or cannot be uploaded (system blocks).</exception>
    public async Task<Mc7Block> ReadBlockAsync(string type, int number, CancellationToken cancellationToken = default)
        => Mc7Block.Parse(await UploadAsync(type, number, cancellationToken).ConfigureAwait(false));

    private async Task<byte[]> UploadAsync(string type, int number, CancellationToken ct)
    {
        Require(S7CommCapabilities.Upload, "the upload of blocks");
        await _uploadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await UploadOneAsync(type, number, ct).ConfigureAwait(false);
        }
        finally
        {
            _uploadGate.Release();
        }
    }

    private async Task<byte[]> UploadOneAsync(string type, int number, CancellationToken ct)
    {
        byte[] start = [0x1D, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x09, 0x5F, .. BlockAddress(type, number)];
        var answer = await ExchangeAsync(S7PduType.Job, start, [], ct).ConfigureAwait(false);
        if (answer.Parameter.Length < 8 || answer.Parameter[0] != 0x1D)
            throw new PlcConnectionException("S7comm: upload of " + type + number + " not started", Host);
        byte[] id = answer.Parameter[4..8];
        var all = new MemoryStream();
        try
        {
            for (int part = 0; part < 10_000; part++)
            {
                var up = await ExchangeAsync(S7PduType.Job, [0x1E, 0x00, 0x00, 0x00, .. id], [], ct).ConfigureAwait(false);
                if (up.Parameter.Length < 2 || up.Parameter[0] != 0x1E || up.Data.Length < 4)
                    throw new PlcConnectionException("S7comm: upload of " + type + number + " broken off", Host);
                int len = S7Read.U16(up.Data, 0);
                all.Write(up.Data, 4, Math.Min(len, up.Data.Length - 4));
                if (up.Parameter[1] == 0x00) break;
            }
        }
        finally
        {
            // always end the upload so that the CPU frees it; an error here must not hide the first one
            try
            {
                await ExchangeAsync(S7PduType.Job, [0x1F, 0x00, 0x00, 0x00, .. id], [], CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is PlcConnectionException or IOException or InvalidDataException)
            {
            }
        }
        return all.ToArray();
    }

    /// <summary>Uploads all blocks (OB, FB, FC, DB, SDB) into a folder: <c>&lt;type&gt;&lt;number&gt;.mc7</c> in the load
    /// memory format, <c>&lt;type&gt;&lt;number&gt;.awl</c> with the statements of code blocks, and <c>index.json</c> with
    /// the head data of every block. Blocks that cannot be read are listed as problems; the upload goes on.</summary>
    public async Task<S7CommUploadResult> UploadProgramAsync(string folder, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Upload, "the upload of blocks");
        Directory.CreateDirectory(folder);
        var blocks = await GetBlocksAsync(false, cancellationToken).ConfigureAwait(false);
        var done = new List<S7CommBlockInfo>();
        var problems = new List<string>();
        var index = new JsonArray();
        foreach (var b in blocks)
        {
            var name = b.Type + b.Number;
            progress?.Report(name);
            try
            {
                var block = await ReadBlockAsync(b.Type, b.Number, cancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(folder, name + ".mc7"), block.Bytes, cancellationToken).ConfigureAwait(false);
                var statements = block.Decode();
                if (statements.Count > 0)
                    await File.WriteAllTextAsync(Path.Combine(folder, name + ".awl"),
                        string.Join("\n", statements.Select(s => s.ToString())) + "\n", cancellationToken).ConfigureAwait(false);
                var info = Info(block);
                done.Add(info);
                index.Add(InfoJson(info));
            }
            catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
            {
                problems.Add(name + ": " + e.Message);
            }
        }
        var root = new JsonObject
        {
            ["host"] = Host,
            ["rack"] = Rack,
            ["slot"] = Slot,
            ["blocks"] = index,
            ["problems"] = new JsonArray(problems.Select(p => (JsonNode)p).ToArray()),
        };
        await File.WriteAllTextAsync(Path.Combine(folder, "index.json"),
            root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken).ConfigureAwait(false);
        return new S7CommUploadResult(folder, done, problems);
    }

    static JsonObject InfoJson(S7CommBlockInfo i) => new()
    {
        ["type"] = i.Type,
        ["number"] = i.Number,
        ["language"] = i.Language,
        ["name"] = i.Name,
        ["family"] = i.Family,
        ["author"] = i.Author,
        ["version"] = i.Version,
        ["loadLength"] = i.LoadLength,
        ["mc7Length"] = i.Mc7Length,
        ["localDataLength"] = i.LocalDataLength,
        ["codeTimestamp"] = i.CodeTimestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        ["interfaceTimestamp"] = i.InterfaceTimestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        ["checksum"] = i.Checksum,
        ["knowHowProtected"] = i.IsKnowHowProtected,
    };
}
