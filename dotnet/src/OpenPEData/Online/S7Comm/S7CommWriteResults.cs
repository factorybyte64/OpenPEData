using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OpenPEData.Online.S7Comm;

/// <summary>Result of writing one address with <see cref="S7CommConnection.WriteValuesAsync"/>.</summary>
/// <param name="Address">Address as given, e.g. <c>MW10:INT</c>.</param>
/// <param name="Before">Value before writing, formatted as the address asks; null when it could not be read.</param>
/// <param name="Value">Value read back after writing; null on error.</param>
/// <param name="Error">Why the address was not written or the value read back differs; null on success.</param>
public sealed record S7CommWriteResult(string Address, string? Before, string? Value, string? Error);

/// <summary>Operating state change of <see cref="S7CommConnection.SetOperatingStateAsync"/>.</summary>
public enum S7CommStateRequest
{
    /// <summary>STOP.</summary>
    Stop,

    /// <summary>Warm restart (German "Neustart"): RUN, the non-retentive data are reset.</summary>
    WarmRestart,

    /// <summary>Cold restart (German "Kaltstart"): RUN, all data take their initial values.</summary>
    ColdRestart,
}

/// <summary>One write action as <see cref="S7CommOptions.Audit"/> receives it.</summary>
/// <param name="Time">Local time of the computer when the action ended.</param>
/// <param name="Host">Host of the CPU.</param>
/// <param name="Cpu">Order number of the CPU, when known.</param>
/// <param name="OperatingState">Operating state of the CPU before the action, when it was read.</param>
/// <param name="Action">write, stop, warm-restart, cold-restart, clock, download, delete,
/// compress or ram-to-rom.</param>
/// <param name="Target">What was changed: the address, the block or the CPU.</param>
/// <param name="Before">Value before the action, where there is one.</param>
/// <param name="After">Value after the action, where there is one.</param>
/// <param name="Error">Why the action failed or was refused; null on success.</param>
public sealed record S7CommAuditEntry(DateTime Time, string Host, string? Cpu, string? OperatingState, string Action,
    string Target, string? Before, string? After, string? Error)
{
    /// <summary>True when the action succeeded.</summary>
    public bool Succeeded => Error is null;
}

/// <summary>Ready-made receivers for <see cref="S7CommOptions.Audit"/>.</summary>
public static class S7CommAuditLog
{
    static readonly object Lock = new();

    /// <summary>Appends each entry as one line of JSON (UTF-8) to <paramref name="path"/>; creates the file and its folder.</summary>
    public static Action<S7CommAuditEntry> File(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path);
        return entry =>
        {
            var line = JsonSerializer.Serialize(new
            {
                time = entry.Time.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture),
                host = entry.Host,
                cpu = entry.Cpu,
                state = entry.OperatingState,
                action = entry.Action,
                target = entry.Target,
                before = entry.Before,
                after = entry.After,
                error = entry.Error,
            });
            lock (Lock)
            {
                if (Path.GetDirectoryName(full) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(full, line + "\n", new UTF8Encoding(false));
            }
        };
    }
}
