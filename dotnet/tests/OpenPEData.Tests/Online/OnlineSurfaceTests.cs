using System.Reflection;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Tests.Online;

/// <summary>Public surface of the online part, and that the tests stay offline.</summary>
public static class OnlineSurfaceTests
{
    static readonly string[] PublicTypes =
    [
        "BlockFile", "BlockFiles", "BlockMonitorAssessment", "BlockMonitorOptions", "BlockMonitorSample", "BlockMonitorVerdict", "DiagnosticEntry", "MonitorRule", "MonitorSafetyInfo", "MonitoredAction", "MonitoredNetwork", "MonitoredStatement", "MonitoredStep", "MonitoredTransition", "NamedValue",
        "NetworkElementStatus", "NetworkOperand", "NetworkPinValue",
        "OnlineAlarm", "OnlineBlock", "OnlineBlockNetworks", "OnlineBlockSource", "OnlineCallEnvironment", "OnlineDbValues", "OnlineModule", "OnlineNetwork", "S7CommPlusOptions", "OnlinePort", "OnlineProfinetInterface", "OnlineUploadResult", "OnlineValueChange", "OnlineVariable",
        "OnlineWriteResult", "PlcAccessDeniedException", "S7CommPlusConnection", "PlcConnectionException", "PlcOperatingState",
        "PlcOperationNotAllowedException", "PlcStatus",
    ];

    [Test]
    public static void OnlyTheFacadeIsPublic()
    {
        var c = new Check("online surface");
        var visible = typeof(S7CommPlusConnection).Assembly.GetExportedTypes()
            .Where(t => t.Namespace is { } n && (n == "OpenPEData.Online.S7CommPlus" || n.StartsWith("OpenPEData.Online.S7CommPlus.", StringComparison.Ordinal))).ToList();
        c.Eq(string.Join(" ", PublicTypes), string.Join(" ", visible.Select(t => t.FullName!["OpenPEData.Online.S7CommPlus.".Length..]).Order(StringComparer.Ordinal)), "public types");
        foreach (var t in visible.Where(t => typeof(Exception).IsAssignableFrom(t)))
            c.True(typeof(OpenPEDataException).IsAssignableFrom(t), t.Name + " derives from OpenPEDataException");
        // no internal type in a public signature
        foreach (var t in visible)
            foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                IEnumerable<Type> used = m switch
                {
                    MethodBase mb => mb.GetParameters().Select(p => p.ParameterType).Concat(mb is MethodInfo mi ? [mi.ReturnType] : []),
                    PropertyInfo p => [p.PropertyType],
                    FieldInfo f => [f.FieldType],
                    _ => [],
                };
                foreach (var u in used.SelectMany(Flatten).Where(u => u.Assembly == t.Assembly))
                    c.True(u.IsVisible, $"{t.Name}.{m.Name} uses {u.Name}");
            }
        var options = new S7CommPlusOptions();
        c.Eq(102, options.Port, "default port");
        c.True(!options.AllowWrite && !options.AllowStateChange, "read-only by default");
        c.True(options.DictionaryPath is null, "no dictionary path by default");
        c.Done();
    }

    static IEnumerable<Type> Flatten(Type t)
    {
        if (t.HasElementType)
            return Flatten(t.GetElementType()!);
        return t.IsGenericType ? t.GetGenericArguments().SelectMany(Flatten).Append(t.GetGenericTypeDefinition()) : [t];
    }

    /// <summary>No test connects: no method of this assembly calls a connect method of the online part or uses sockets.</summary>
    [Test]
    public static void TestsOpenNoConnection()
    {
        var c = new Check("tests stay offline");
        var asm = typeof(OnlineSurfaceTests).Assembly;
        c.True(!asm.GetReferencedAssemblies().Any(a => a.Name is "System.Net.Sockets" or "System.Net.Http" or "System.Net.Security"), "no network assembly referenced");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var methods = 0;
        foreach (var t in asm.GetTypes())
            foreach (var m in t.GetMethods(all).Cast<MethodBase>().Concat(t.GetConstructors(all)))
            {
                var il = m.GetMethodBody()?.GetILAsByteArray();
                if (il is null)
                    continue;
                methods++;
                for (var i = 0; i + 4 < il.Length; i++)
                {
                    // call, callvirt, newobj, ldftn
                    if (il[i] is not (0x28 or 0x6F or 0x73) && !(il[i] == 0xFE && il[i + 1] == 0x06))
                        continue;
                    var at = il[i] == 0xFE ? i + 2 : i + 1;
                    if (at + 4 > il.Length)
                        continue;
                    MethodBase? callee;
                    try
                    {
                        callee = asm.ManifestModule.ResolveMethod(BitConverter.ToInt32(il, at), t.IsGenericType ? t.GetGenericArguments() : null,
                            m.IsGenericMethod ? m.GetGenericArguments() : null);
                    }
                    catch (Exception)
                    {
                        continue;   // not a method token at this position
                    }
                    var owner = callee?.DeclaringType;
                    if (owner is null)
                        continue;
                    var connects = owner.Namespace is { } n && n.StartsWith("OpenPEData.Online.S7CommPlus", StringComparison.Ordinal) &&
                                   callee!.Name.StartsWith("Connect", StringComparison.Ordinal);
                    if (connects || owner.Namespace is "System.Net.Sockets" or "System.Net.Http")
                        c.Fail($"{t.Name}.{m.Name} calls {owner.Name}.{callee!.Name}");
                }
            }
        c.True(methods > 100, "methods scanned");
        c.Done();
    }
    [Test]
    public static void BlockFolders()
    {
        var c = new Check("block files");
        var blocks = BlockFiles.Read(Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures"));
        c.Eq("FB13 FC1 FC2 FC7", string.Join(" ", blocks.Select(b => b.Networks.Block.Type + b.Networks.Block.Number).Order(StringComparer.Ordinal)), "blocks found");
        var fc2 = blocks.First(b => b.Networks.Block is { Type: "FC", Number: 2 });
        c.True(fc2.Networks.Networks.Count > 0 && fc2.Networks.Networks.All(n => n.Xml.StartsWith("<Network", StringComparison.Ordinal)), "networks");
        c.True(fc2.Networks.Operands.Count > 0, "operands");
        c.Eq(BlockMonitorVerdict.Refused, fc2.Assessment.Verdict, "no code points: structure only");
        c.Eq(BlockMonitorVerdict.Graph, blocks.First(b => b.Networks.Block.Number == 13).Assessment.Verdict, "GRAPH block");
        c.Eq(1, BlockFiles.Read(Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", "FC2")).Count, "a block folder itself");
        c.Done();
    }

    [Test]
    public static void DiagnosticTexts()
    {
        var c = new Check("diagnostic texts");
        var raw = new byte[52];
        raw[1] = 1; raw[3] = 0x5E; raw[12] = 0x44; raw[13] = 0x29;      // incoming, security, event 16#4429
        raw[16] = 0x81; raw[17] = 0x05; raw[18] = 0x06; raw[19] = 0x00;  // session id
        var entry = OpenPEData.Online.S7CommPlus.Diagnostics.DiagBufferEntry.Decode(1, raw)!;

        var builtIn = S7CommPlusConnection.ToPublic(entry, null);
        c.Eq("Security", builtIn.Category, "category of class 0x5E");
        c.Eq("Event 16#4429", builtIn.Text, "no text list and not in the built-in table: the id");

        var lib = new OpenPEData.Online.S7CommPlus.Diagnostics.CpuTextLibrary();
        lib.Lists[0x0002] = new() { [0x4429] = "Session authentication not successful\n SessionID @3W%u@-@4W%u@" };
        lib.Lists[0x00FF] = new() { [0x5E] = "Security event: @1W%t#2W@" };
        var fromCpu = S7CommPlusConnection.ToPublic(entry, new OpenPEData.Online.S7CommPlus.Diagnostics.DiagTextFormatter(lib));
        c.Eq("Security event: Session authentication not successful", fromCpu.Text, "text from the text lists of the CPU");
        c.Eq(1, fromCpu.Details.Count(d => d.StartsWith("SessionID", StringComparison.Ordinal)), "session id once");
        c.Done();
    }
}
