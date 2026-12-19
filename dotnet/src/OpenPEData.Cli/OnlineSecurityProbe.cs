using System.Text;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Cli;

/// <summary>
/// Read-only probe of the security-relevant attributes, to compare what a CPU serves at different
/// protection levels or user roles. For every target it reports
/// SERVED (with the value size) or BLOCKED (with the CPU's return code). Nothing is written.
///   secprobe [out.md] [--pw password [--user name]]
/// The objects are discovered automatically (first block, PKI container, user/credential objects).
/// </summary>
static class OnlineSecurityProbe
{
    private record Target(string Area, uint Obj, uint Attr, string Name);

    public static async Task<int> RunAsync(string[] args)
    {
        string host = args[1];
        string Opt(string n, string def) => Array.IndexOf(args, n) is int i and > 0 && i + 1 < args.Length ? args[i + 1] : def;
        // the out file is the first positional arg after the host (not a flag, not a flag's value)
        var flagValues = new[] { Opt("--user", "\0"), Opt("--pw", "\0") };
        string? outPath = args.Skip(2).FirstOrDefault(a => !a.StartsWith("--") && !flagValues.Contains(a));
        // --pw <password> [--user <name>] legitimates before reading (to show the attributes unlock)
        string? pw = Array.IndexOf(args, "--pw") >= 0 ? Opt("--pw", "") : null;
        string user = Opt("--user", "");
        Console.OutputEncoding = Encoding.UTF8;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = cts.Token;
        using var client = new S7CommPlusClient();
        await client.ConnectAsync(host, ct: ct);
        await client.CreateSessionAsync(ct);
        await client.SessionSetupAsync(ct);

        var lines = new List<string>();
        void Say(string s) { Console.WriteLine(s); lines.Add(s); }

        string legit = "anonymous (no legitimation)";
        if (pw is not null)
        {
            try { var scheme = await client.LegitimateAutoAsync(pw, user, ct); legit = $"legitimated as \"{(user.Length > 0 ? user : "<full access>")}\" ({scheme})"; }
            catch (Exception ex) { legit = $"legitimation FAILED: {ex.Message}"; }
        }

        // --- context: protection level, whether the program is browsable --------------------------
        string paom = client.SessionPaomString ?? "?";
        var (rvEff, eff) = await client.GetVarSubStreamedAsync(client.SessionId, (ushort)S7Ids.EffectiveProtectionLevel, ct);
        Say($"# Security probe — {host}");
        Say("");
        Say($"CPU `{paom}`, EffectiveProtectionLevel = {(unchecked((long)rvEff) < 0 ? $"error 0x{rvEff:X}" : eff.Scalar?.ToString())}, {legit}");

        var blocks = await SafeExplore(client, S7Ids.PlcProgramRid, ct, recursive: true);
        uint? firstFb = blocks.FirstOrDefault(o => o.RelationId >> 16 == 0x8A12)?.RelationId
                        ?? blocks.FirstOrDefault(o => o.RelationId >> 16 is 0x8A13 or 0x8A32)?.RelationId;
        Say($"PLCProgram Explore: {blocks.Count} objects" + (blocks.Count == 0 ? " (blocked — no legitimation?)" : ""));
        Say("");

        // --- discover the credential/user/pki objects ---------------------------------------------
        var users = new List<(uint rid, uint attr, string name)>();
        foreach (uint area in new uint[] { 0x8947, 0x8942 })       // UMAC UserStore items / 1500 user credentials
            foreach (var o in await SafeExplore(client, (area << 16) | 0, ct, recursive: true))
            {
                if (o.ClassId == 8513) users.Add((o.RelationId, 8525, $"Credential {o.RelationId:X8}"));    // UMAC CredentialData
                if (o.ClassId == 8079) users.Add((o.RelationId, 8081, $"UserCredentials {o.RelationId:X8}")); // 1500 UserConfData
            }

        var targets = new List<Target>
        {
            new("password", 0x32, 7918, "CPUPassword"),
            new("password", 0x32, 7919, "CPUPassword2"),
            new("password", 0x32, 7920, "CPUPassword3"),
            new("password", 0x32, 7921, "CPUPasswordFailsafe"),
            new("pki", 0x73, 4711, "PkiContainer.PrivateKey"),
        };
        if (firstFb is uint fb)
        {
            targets.Add(new("code", fb, 2580, "block.Code (MC7+)"));
            targets.Add(new("code", fb, 2537, "block.OptimizeInfo"));
            targets.Add(new("source", fb, 2544, "block.InterfaceDescription"));
        }
        foreach (var (rid, attr, name) in users.Take(6))
            targets.Add(new("credential", rid, attr, name));

        Say("| Result | Category | Object.Attr | Name | Size / code |");
        Say("|---|---|---|---|---|");
        foreach (var t in targets)
        {
            string result, size;
            try
            {
                var (rv, pv) = await client.GetVarSubStreamedAsync(t.Obj, (ushort)t.Attr, ct);
                if (unchecked((long)rv) < 0) { result = "**BLOCKED**"; size = $"0x{rv:X}"; }
                else { result = "SERVED"; size = DescribeSize(pv); }
            }
            catch (Exception ex) { result = "error"; size = ex.GetType().Name; }
            Say($"| {result} | {t.Area} | 0x{t.Obj:X}.{t.Attr} | {t.Name} | {size} |");
        }
        Say("");
        Say("SERVED = the CPU returned the value at this protection level (a confidential attribute that is "
            + "readable); BLOCKED = refused (return code). Compare against the full-access baseline to see "
            + "what a restricted level protects. No value content is printed.");

        try { await client.CloseSessionAsync(ct); } catch { }
        if (outPath is not null) { System.IO.File.WriteAllLines(outPath, lines); Console.Error.WriteLine($"written {outPath}"); }
        return 0;
    }

    private static string DescribeSize(PValue v)
    {
        if (v.Members is { } m)
        {
            int n = m.Values.Sum(x => x.Scalar is byte[] b ? b.Length : 0);
            return $"struct, {n} B payload";
        }
        if (v.Scalar is byte[] bb) return bb.Length == 0 ? "empty blob" : $"blob {bb.Length} B";
        return v.ToString();
    }

    private static async Task<List<PObject>> SafeExplore(S7CommPlusClient c, uint rid, CancellationToken ct, bool recursive = false)
    {
        try
        {
            var (rv, objs, _, _) = await c.ExploreRawAsync(rid, 0, new uint[] { 233 }, recursive, ct);
            return unchecked((long)rv) < 0 ? new List<PObject>() : Flatten(objs).ToList();
        }
        catch { return new List<PObject>(); }
    }

    private static IEnumerable<PObject> Flatten(IEnumerable<PObject> objs)
    {
        foreach (var o in objs)
        {
            yield return o;
            foreach (var c in Flatten(o.Children)) yield return c;
        }
    }
}
