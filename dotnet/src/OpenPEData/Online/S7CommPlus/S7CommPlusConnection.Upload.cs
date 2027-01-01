using System.Diagnostics;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Blocks.Export;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>The result of <see cref="S7CommPlusConnection.UploadProgramAsync"/>.</summary>
/// <param name="Folder">The folder the files were written to.</param>
/// <param name="Blocks">Number of blocks in the CPU.</param>
/// <param name="Failed">Number of blocks that could not be read.</param>
/// <param name="Problems">Notes on single blocks.</param>
public sealed record OnlineUploadResult(string Folder, int Blocks, int Failed, IReadOnlyList<string> Problems);

public sealed partial class S7CommPlusConnection
{
    /// <summary>
    /// Reads the whole program of the CPU into a folder: every OB, FB, FC, UDT and DB as external source
    /// (<c>source/</c>: .scl, .db, .udt, .awl), as document for the import into TIA Portal V21 (<c>sd/</c>: SIMATIC SD
    /// .s7dcl and .s7res; STL blocks as .awl, GRAPH blocks as SimaticML .xml, which SIMATIC SD does not cover) and as readable
    /// text (<c>&lt;type&gt;/</c>), the current values of every data block and the PLC tags as CSV, and an index
    /// (<c>README.md</c>). Nothing is written to the CPU.
    /// </summary>
    /// <param name="folder">Target folder; created when missing.</param>
    /// <param name="keepXml">Also write the XML parts of every block.</param>
    /// <param name="progress">Receives one line per block.</param>
    public Task<OnlineUploadResult> UploadProgramAsync(string folder, bool keepXml = false, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        return RunStepsAsync("upload the program", async (ct, nextStep) =>
        {
            var sw = Stopwatch.StartNew();
            var status = await _client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
            var blocks = await _client.ListBlocksAsync(ct).ConfigureAwait(false);
            string[] order = ["OB", "FB", "FC", "UDT", "DB"];
            var program = blocks.Where(b => b.IsProgramBlock).OrderBy(b => Array.IndexOf(order, b.Type)).ThenBy(b => b.Number).ToList();
            Directory.CreateDirectory(folder);
            var typeNames = blocks.Where(b => b.IsProgramBlock).ToDictionary(b => b.RelationId, b => b.Name);
            var bom = new UTF8Encoding(true);
            var plain = new UTF8Encoding(false);   // a value with half a surrogate pair is written with a replacement character

            var index = new StringBuilder();
            index.AppendLine($"# PLC program of {Host}");
            index.AppendLine();
            index.AppendLine($"Read on {DateTime.Now:yyyy-MM-dd HH:mm:ss}.");
            index.AppendLine();
            index.AppendLine($"- CPU: {status.OrderNumber}, serial {status.SerialNumber}, firmware {status.Firmware}");
            index.AppendLine($"- Operating state: {status.OperatingState}");
            index.AppendLine();
            index.AppendLine("| Block | Name | Language / content | File | Note |");
            index.AppendLine("|---|---|---|---|---|");
            int failed = 0;
            var problems = new List<string>();
            foreach (var b in program)
            {
                ct.ThrowIfCancellationRequested();
                nextStep();   // the time limit holds for one block, not for the whole program
                string safe = string.Concat(b.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                string dir = Path.Combine(folder, b.Type);
                Directory.CreateDirectory(dir);
                string baseName = $"{b.Type}{b.Number}_{safe}";
                string note = "", lang = "", file = "";
                try
                {
                    var src = await BlockSourceReader.ReadAsync(_client, b, blocks, _dictionaries, ct).ConfigureAwait(false);
                    lang = Languages(src);
                    var model = BlockModel.From(src, rid => typeNames.TryGetValue(rid, out var tn) ? tn : null);
                    if (ExternalSourceWriter.Extension(model) is { } ext)
                    {
                        Directory.CreateDirectory(Path.Combine(folder, "source"));
                        string sf = Path.Combine("source", safe + ext);
                        await File.WriteAllTextAsync(Path.Combine(folder, sf), ExternalSourceWriter.Write(model), bom, ct).ConfigureAwait(false);
                        file = sf;
                    }
                    if (model.HasOtherValues && !model.IsGraph) note = "start values below array elements are not part of the declaration";
                    Directory.CreateDirectory(Path.Combine(folder, "sd"));
                    try
                    {
                        var documents = BlockDocument.Write(model);
                        foreach (var (extension, content) in documents)
                            await File.WriteAllTextAsync(Path.Combine(folder, "sd", safe + extension), content, bom, ct).ConfigureAwait(false);
                        file += (file.Length > 0 ? ", " : "") + Path.Combine("sd", safe + documents[0].extension);
                    }
                    catch (NotSupportedException ex)
                    {
                        note += (note.Length > 0 ? "; " : "") + "no document for the import: " + ex.Message;
                    }
                    if (src.Source is not null)
                    {
                        string rf = Path.Combine(b.Type, baseName + ".scl");
                        await File.WriteAllTextAsync(Path.Combine(folder, rf), src.Source, ct).ConfigureAwait(false);
                        file = rf + ", " + file;
                        if (src.Source.Contains("/*?", StringComparison.Ordinal) || src.Source.Contains("<Ref ", StringComparison.Ordinal))
                            note += (note.Length > 0 ? "; " : "") + "contains unmapped tokens";
                    }
                    else note += (note.Length > 0 ? "; " : "") + "source not rendered: " + src.SourceError;
                    if (keepXml)
                    {
                        string xdir = Path.Combine(dir, baseName + "_xml");
                        Directory.CreateDirectory(xdir);
                        foreach (var a in src.Attributes.Where(a => a.Xml is not null))
                            await File.WriteAllTextAsync(Path.Combine(xdir, $"{a.Id}{a.Suffix}_{a.Kind}.xml"), a.Xml!, ct).ConfigureAwait(false);
                        // the header attributes the exporters use (language, retain, title, comment): "id key value" per line
                        var meta = new List<string> { $"block {b.Type} {b.Number} {b.RelationId:X8} {b.Name}" };
                        foreach (var a in src.Attributes.Where(a => a.Id is 2523 or 3606 or 4287 or 4288))
                        {
                            if (a.Value.Items is { } items)
                                for (int i = 0; i < items.Count; i++)
                                    if (items[i] is string s && s.Length > 0)
                                        meta.Add($"{a.Id} {(a.Value.SparseKeys is { } k ? k[i] : 0)} {s.Replace("\r", "").Replace("\n", "\\n")}");
                            if (a.Value.Scalar is { } sc and not byte[]) meta.Add($"{a.Id} 0 {sc}");
                        }
                        await File.WriteAllLinesAsync(Path.Combine(xdir, "meta.txt"), meta, ct).ConfigureAwait(false);
                    }
                    if (b.Type == "DB")
                    {
                        try
                        {
                            var vals = await DbReader.ReadAsync(_client, b, ct).ConfigureAwait(false);
                            string csv = Path.Combine(b.Type, baseName + ".values.csv");
                            var lines = new List<string> { "Name;Type;Value" };
                            lines.AddRange(vals.Variables.Select(v => $"{v.Name};{v.TypeName};{v.Value}"));
                            await File.WriteAllLinesAsync(Path.Combine(folder, csv), lines, plain, ct).ConfigureAwait(false);
                            file += ", " + csv;
                            lang += $"{vals.Variables.Count} values";
                            if (vals.Problems.Count > 0) note += (note.Length > 0 ? "; " : "") + string.Join("; ", vals.Problems.Take(3));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            note += (note.Length > 0 ? "; " : "") + "values: " + ex.Message;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    note = ex.Message;
                }
                if (note.Length > 0) problems.Add($"{b.Type}{b.Number} {b.Name}: {note}");
                index.AppendLine($"| {b.Type}{b.Number} | {b.Name} | {lang} | {file.Replace('\\', '/')} | {note} |");
                progress?.Report($"{b.Type}{b.Number,-5} {b.Name,-32} {lang,-26} {(note.Length > 0 ? "! " + note : "")}".TrimEnd());
            }
            nextStep();
            try
            {
                var tags = await TagReader.ReadAsync(_client, true, ct).ConfigureAwait(false);
                var lines = new List<string> { "Address;Name;Type;Value" };
                lines.AddRange(tags.OrderBy(t => "IQMTC".IndexOf(t.Area[0])).ThenBy(t => t.SortKey).Select(t => $"{t.Address};{t.Name};{t.TypeName};{t.Value}"));
                await File.WriteAllLinesAsync(Path.Combine(folder, "PLC-tags.csv"), lines, plain, ct).ConfigureAwait(false);
                index.AppendLine();
                index.AppendLine($"PLC tags: {tags.Count} in `PLC-tags.csv`.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems.Add("PLC tags: " + ex.Message);
            }
            if (Directory.EnumerateFiles(Path.Combine(folder, "sd"), "*.awl").Any())
            {
                index.AppendLine();
                index.AppendLine("Import of `sd` into TIA Portal V21: the `.s7dcl` and `.xml` files first, then compile, then the `.awl` files as external sources " +
                                 "(they need compiled data blocks), then the instance data blocks of the STL blocks.");
            }
            index.AppendLine();
            index.AppendLine($"{program.Count} blocks, {program.Count - failed} read, {failed} failed, {problems.Count} with notes; " +
                             $"{sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s.");
            await File.WriteAllTextAsync(Path.Combine(folder, "README.md"), index.ToString(), ct).ConfigureAwait(false);
            return new OnlineUploadResult(Path.GetFullPath(folder), program.Count, failed, problems);
        }, cancellationToken);
    }

    /// <summary>Languages of the networks, empty for DB and UDT.</summary>
    private static string Languages(Blocks.BlockSource src)
    {
        var langs = src.Attributes.Where(a => a.Id == 2533 && a.Xml is not null)
            .SelectMany(a => System.Text.RegularExpressions.Regex.Matches(a.Xml!, "<Network Lang=\"([A-Z_]+)\"").Select(m => m.Groups[1].Value))
            .Select(l => l switch
            {
                "LAD_CLASSIC" => "LAD", "FBD_CLASSIC" => "FBD", var x when x.StartsWith("GRAPH", StringComparison.Ordinal) => "GRAPH", var x => x,
            })
            .Distinct().ToList();
        return langs.Count > 0 ? string.Join("+", langs) : "";
    }
}
