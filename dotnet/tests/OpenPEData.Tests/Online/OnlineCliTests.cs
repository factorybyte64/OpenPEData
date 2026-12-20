using System.Text;

namespace OpenPEData.Tests.Online;

/// <summary>The online command of the CLI as far as it runs without a CPU: usage and refused commands.</summary>
public static class OnlineCliTests
{
    [Test]
    public static void RefusedBeforeConnecting()
    {
        var exe = Path.Combine(Program.Root, "dotnet", "src", "OpenPEData.Cli", "bin", "Release", "net10.0", "OpenPEData.Cli.exe");
        if (!File.Exists(exe))
            throw new TestFailure("CLI not built: " + exe + " (dotnet build dotnet\\src\\OpenPEData.Cli -c Release)");
        var c = new Check("online CLI");
        // "host.invalid" never resolves: a command that got as far as connecting would end with exit code 1
        foreach (var (args, text) in new (string[], string)[]
        {
            (["online"], "Usage: OpenPEData online"),
            (["online", "host.invalid"], "Usage: OpenPEData online"),
            (["online", "host.invalid", "status", "--bogus"], "unknown switch: --bogus"),
            (["online", "host.invalid", "block", "FB", "x"], "Usage: OpenPEData online"),
            (["online", "host.invalid", "status", "--port=0"], "Usage: OpenPEData online"),
            (["online", "host.invalid", "write", "Tag=1"], "needs --allow-write"),
            (["online", "host.invalid", "write", "Tag=1", "--allow-state-change"], "needs --allow-write"),
            (["online", "host.invalid", "setstate", "stop"], "needs --allow-state-change"),
            (["online", "host.invalid", "setstate", "stop", "--allow-write"], "needs --allow-state-change"),
            (["online", "host.invalid", "setstate", "halt", "--allow-state-change"], "Usage: OpenPEData online"),
        })
        {
            var (o, e, rc) = DifferentialTests.Exec(exe, args);
            var what = string.Join(" ", args);
            c.Eq(2, rc, what + ": exit code");
            c.Eq(0, o.Length, what + ": nothing on stdout");
            c.True(Encoding.UTF8.GetString(e).Contains(text, StringComparison.Ordinal), what + ": message");
        }
        c.Done();
    }
}
