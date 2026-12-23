using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Cli;

/// <summary>Output of the commands read and poll: text, JSON lines and CSV.</summary>
static class OnlineValues
{
    // one object per line; NaN and Infinity as strings, JSON has no numbers for them
    static readonly JsonSerializerOptions JsonLine = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    static readonly JsonSerializerOptions JsonIndented = new(JsonLine) { WriteIndented = true };

    static object Json(OnlineValue v) => new
    {
        v.Name,
        v.DataType,
        Value = v.Value is byte[] bytes ? bytes.Select(b => (int)b).ToArray() : v.Value,   // not as Base64
        v.Text,
        v.Error,
    };

    static string Line(OnlineValue v) => v.Succeeded ? $"{v.Name}={v.Text}" : $"{v.Name}: {v.Error}";

    public static async Task<int> ReadAsync(S7CommPlusConnection plc, IReadOnlyList<string> variables, bool json, Action<string> print, CancellationToken ct)
    {
        var values = await plc.ReadValuesAsync(variables, ct);
        if (json)
            print(JsonSerializer.Serialize(values.Select(Json), JsonIndented));
        else
            foreach (var v in values)
                print(v.Succeeded ? $"{v.Name}\t{v.DataType}\t{v.Text}" : $"{v.Name}\t{v.DataType}\terror: {v.Error}");
        return values.All(v => v.Succeeded) ? 0 : 1;
    }

    /// <summary>Polls until Ctrl+C or for <paramref name="count"/> lines. Messages about the connection go to
    /// <paramref name="note"/>, so the output holds values only.</summary>
    public static async Task<int> PollAsync(string host, IReadOnlyList<string> variables, S7CommPlusOptions connection, PollOptions options,
        int count, bool json, string? csvFile, Action<string> print, Action<string> note, CancellationToken ct)
    {
        options = options with { Connection = new Connection(note) };
        using var csv = csvFile is null ? null : new CsvLog(csvFile, note);
        var lines = 0;
        await foreach (var sample in S7CommPlusPoller.RunAsync(host, variables, connection, options, ct))
        {
            var time = sample.TimestampUtc.ToLocalTime();
            print(json
                ? JsonSerializer.Serialize(new { sample.Number, sample.TimestampUtc, DurationMs = sample.Duration.TotalMilliseconds, Values = sample.Values.Select(Json) }, JsonLine)
                : time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + string.Join("  ", sample.Values.Select(Line)));
            csv?.Write(sample);
            if (count > 0 && ++lines >= count)
                break;
        }
        return 0;
    }

    sealed class Connection(Action<string> note) : IProgress<PollConnectionState>
    {
        public void Report(PollConnectionState s)
        {
            var time = s.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            note(s.IsConnected ? $"{time}  connected again" : $"{time}  no connection: {s.Error} Next attempt in {s.RetryIn?.TotalSeconds:0.#} s.");
        }
    }

    /// <summary>One line per reading, one column per value; a file with the same columns is continued.</summary>
    sealed class CsvLog(string file, Action<string> note) : IDisposable
    {
        const char Separator = ';';
        StreamWriter? writer;
        string[] names = [];
        bool changed;

        public void Write(OnlineSample sample)
        {
            if (writer is null)
                Open([.. sample.Values.Select(v => v.Name)]);
            else if (!changed && !sample.Values.Select(v => v.Name).SequenceEqual(names))
            {
                changed = true;
                note($"{file}: the variables have changed in the CPU; values without a column are left out.");
            }
            var byName = new Dictionary<string, OnlineValue>(StringComparer.Ordinal);
            foreach (var v in sample.Values)
                byName.TryAdd(v.Name, v);
            writer!.WriteLine(string.Join(Separator, names.Select(n => byName.GetValueOrDefault(n)?.Text ?? "")
                .Prepend(sample.TimestampUtc.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)).Select(Quote)));
        }

        void Open(string[] columns)
        {
            names = columns;
            var header = string.Join(Separator, columns.Prepend("Time").Select(Quote));
            var continued = File.Exists(file) && new FileInfo(file).Length > 0;
            if (continued && File.ReadLines(file).First() != header)
                throw new IOException($"{file} exists and has other columns; give another file.");
            writer = new StreamWriter(file, append: true, new UTF8Encoding(false)) { AutoFlush = true };
            if (!continued)
                writer.WriteLine(header);
        }

        static string Quote(string field) =>
            field.AsSpan().IndexOfAny("\";\r\n") < 0 ? field : "\"" + field.Replace("\"", "\"\"") + "\"";

        public void Dispose() => writer?.Dispose();
    }
}
