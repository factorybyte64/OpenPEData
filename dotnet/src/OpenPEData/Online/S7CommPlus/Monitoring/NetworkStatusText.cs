using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>A block call: the instance (multi-instance member or global instance DB) or the called FC, and the return code point.</summary>
internal sealed record CallSite(string? Instance, bool GlobalInstance, string CalleeName, int FcNumber, uint ReturnCodePoint);

/// <summary>Status of one SCL statement in a sample.</summary>
internal sealed record StatementStatus(SclStatement Statement, bool Executed, bool? Rlo,
    IReadOnlyList<(string Name, string Value)> Reads, (string Name, string Value)? Target);

/// <summary>Status of one network (LAD/FBD: elements, SCL: statements).</summary>
internal sealed record NetworkStatus(int Number, string Language, bool? Executed, uint CodePoint,
    IReadOnlyList<ElementStatus> Elements, IReadOnlyList<StatementStatus> Statements);

/// <summary>The SCL statements of a block and the text form of a sample.</summary>
internal static class NetworkStatusText
{
    /// <summary>Every SCL statement of the block with the number of its network.</summary>
    public static IEnumerable<(int Network, SclStatement Statement)> SclStatements(BlockSource source)
    {
        int n = 0;
        foreach (var net in source.Networks)
        {
            n++;
            if (net.Elements().Any(e => e.Name.LocalName == "FlgNet")) continue;
            if (!((string?)net.Attribute("Lang") ?? "").StartsWith("SCL", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var st in new SclNetwork(n, net).Statements) yield return (n, st);
        }
    }

    /// <summary>Plain-text rendering of a sample (one block per network).</summary>
    public static string Render(IReadOnlyList<NetworkStatus> status)
    {
        static string B(bool? b) => b switch { true => "1", false => "0", null => "?" };
        var sb = new StringBuilder();
        foreach (var n in status)
        {
            sb.Append($"Network {n.Number} ({n.Language}) @0x{n.CodePoint:X}: ")
              .AppendLine(n.Executed switch { true => "executed", false => "not executed", null => "?" });
            foreach (var e in n.Elements.Where(_ => n.Language == "STL"))
            {
                // STL like TIA: RLO and value per line
                sb.Append($"   {e.Text,-22} RLO={B(e.PowerOut)}");
                foreach (var (_, name, val) in e.Operands) sb.Append(name.Length > 0 ? $"   {name} = {val}" : "   " + val);
                sb.AppendLine();
            }
            foreach (var e in n.Elements.Where(_ => n.Language != "STL"))
            {
                sb.Append($"   {e.Text,-22} in={B(e.PowerIn)} out={B(e.PowerOut)}");
                foreach (var (pin, name, val) in e.Operands) sb.Append($"   {pin}: {name} = {val}");
                sb.AppendLine();
            }
            foreach (var s in n.Statements)
            {
                string ind = new(' ', 3 + 2 * s.Statement.Depth);
                string mark = !s.Executed ? "[-]" : "   ";
                sb.Append($"{ind}{mark} {s.Statement.Text}");
                var parts = new List<string>();
                if (s.Rlo is { } rlo) parts.Add("Result = " + (rlo ? "TRUE" : "FALSE"));
                if (s.Target is { } t) parts.Add($"{t.Name} = {t.Value}");
                parts.AddRange(s.Reads.Select(r => $"{r.Name} = {r.Value}"));
                if (parts.Count > 0) sb.Append("   // ").Append(string.Join(", ", parts));
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }
}
