using System.Text;
using OpenPEData.Online.S7CommPlus;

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

    /// <summary>A CPU that cannot be reached: the message says why, for each kind of network error.</summary>
    [Test]
    public static void NotReachable()
    {
        var c = new Check("CPU not reachable");
        foreach (var (error, text) in new[] { (10060, "did not answer in time"), (10061, "refuses the connection"), (10065, "no route"), (11001, "is not known") })
            c.True(S7CommPlusConnection.NotReachable(error)?.Contains(text, StringComparison.Ordinal) == true, text);
        c.Eq(null, S7CommPlusConnection.NotReachable(10054), "another error keeps its own message");
        c.True(S7CommPlusConnection.Wrap(new S7ReturnCodeException("job", S7ReturnCodeException.BlockAlreadyMonitored), "192.0.2.1", "monitor the block").Message
            .StartsWith("The block is already monitored over another connection", StringComparison.Ordinal), "block monitored by another connection");
        c.True(S7CommPlusConnection.Wrap(new S7ReturnCodeException("job", 0x8000000000000001), "192.0.2.1", "monitor the block").Message
            .Contains("0x8000000000000001", StringComparison.Ordinal), "another return value is shown");
        c.Eq("Could not connect: the CPU 192.0.2.1 did not answer in time.", S7CommPlusConnection.Wrap(new OperationCanceledException(), "192.0.2.1", "connect").Message, "time limit");
        c.Eq("Could not connect (192.0.2.1): closed", S7CommPlusConnection.Wrap(new System.IO.IOException("closed"), "192.0.2.1", "connect").Message, "connection closed");
        c.Done();
    }
}
