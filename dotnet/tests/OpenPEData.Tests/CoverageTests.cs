using System.Reflection;
using System.Text.RegularExpressions;

namespace OpenPEData.Tests;

/// <summary>Every public method of the STEP 7 areas and of S7comm is reachable in the viewer and in the CLI: its name is called in
/// the sources of both. Methods that only serve a caller (JSON of a part, operators of records) are listed with the
/// reason.</summary>
public static class CoverageTests
{
    static readonly string[] Namespaces = ["OpenPEData.Projects.Step7", "OpenPEData.Blocks.Mc7", "OpenPEData.Online.S7Comm"];

    /// <summary>Method names that need no own place: the viewer and the CLI reach them through another method.</summary>
    static readonly Dictionary<string, string> Exempt = new()
    {
        ["ToJson"] = "JSON of a part: written by the JSON of the whole result (CLI --json)",
        ["GetStructure"] = "the JSON tree of ToJson",
        ["Dispose"] = "using",
        ["DisposeAsync"] = "await using",
    };

    [Test]
    public static void ViewerAndCliCallEveryMethod()
    {
        var c = new Check("public methods of Projects.Step7, Blocks.Mc7 and Online.S7Comm in the viewer and the CLI");
        var viewer = Sources(Path.Combine(Program.Root, "ui", "OpenPEData.Viewer"));
        var cli = Sources(Path.Combine(Program.Root, "dotnet", "src", "OpenPEData.Cli"));
        var methods = typeof(OpenPEData.Projects.Step7.Step7Project).Assembly.GetExportedTypes()
            .Where(t => Namespaces.Contains(t.Namespace))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => !m.IsSpecialName && m.DeclaringType == m.ReflectedType && !IsRecordMember(m))
            .Select(m => (Type: m.DeclaringType!.Name, m.Name)).Distinct().OrderBy(m => m.Type).ThenBy(m => m.Name).ToList();
        foreach (var (type, name) in methods)
        {
            if (Exempt.ContainsKey(name))
                continue;
            var call = new Regex(@"\b" + Regex.Escape(name) + @"\s*[(<]");
            c.True(call.IsMatch(viewer), $"viewer calls {type}.{name}");
            c.True(call.IsMatch(cli), $"CLI calls {type}.{name}");
        }
        c.Done();
    }

    static bool IsRecordMember(MethodInfo m) =>
        m.Name is "ToString" or "Equals" or "GetHashCode" or "Deconstruct" or "<Clone>$" or "PrintMembers";

    static string Sources(string folder) =>
        string.Join("\n", Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));
}
