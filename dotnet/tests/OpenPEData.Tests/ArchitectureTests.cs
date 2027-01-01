using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace OpenPEData.Tests;

/// <summary>Structure of the one library: which namespaces are public, which area may use which, and the public API as a
/// fixed list (public-api.txt; OpenPEData.Tests.exe --write-public-api writes it anew after an intended change).</summary>
public static class ArchitectureTests
{
    static readonly Assembly Library = typeof(OpenPEDataException).Assembly;

    /// <summary>The namespaces that may hold public types.</summary>
    static readonly string[] PublicNamespaces =
    [
        "OpenPEData",
        "OpenPEData.Blocks.Mc7",
        "OpenPEData.Graphics",
        "OpenPEData.Online",
        "OpenPEData.Online.S7Comm",
        "OpenPEData.Online.S7CommPlus",
        "OpenPEData.Projects.Step7",
        "OpenPEData.Projects.Tia",
        "OpenPEData.Projects.Tia.Rendering",
        "OpenPEData.Projects.Tia.Rendering.Elements",
    ];

    /// <summary>Names of the structure levels; no type may be called like one of them.</summary>
    static readonly string[] ReservedTypeNames = ["Tia", "Step7", "S7Comm", "S7CommPlus", "Mc7", "Blocks", "Graphics", "Projects", "Online", "Internal"];

    enum Area { Root, OnlineCommon, Graphics, Internal, Mc7, Tia, Step7, S7Comm, S7CommPlus }

    /// <summary>What an area may use besides itself. The four areas for project files and protocols never use each other.</summary>
    static readonly Dictionary<Area, Area[]> Allowed = new()
    {
        [Area.Root] = [],
        [Area.OnlineCommon] = [Area.Root],
        [Area.Graphics] = [Area.Root, Area.Internal],
        [Area.Internal] = [Area.Root, Area.Graphics],
        [Area.Mc7] = [Area.Root, Area.Graphics, Area.Internal],
        [Area.Tia] = [Area.Root, Area.Graphics, Area.Internal],
        [Area.Step7] = [Area.Root, Area.Graphics, Area.Internal, Area.Mc7],
        [Area.S7Comm] = [Area.Root, Area.OnlineCommon, Area.Graphics, Area.Internal, Area.Mc7],
        [Area.S7CommPlus] = [Area.Root, Area.OnlineCommon, Area.Internal],
    };

    static bool In(string ns, string area) => ns == area || ns.StartsWith(area + ".", StringComparison.Ordinal);

    static Area? AreaOf(Type t)
    {
        while (t.HasElementType)
            t = t.GetElementType()!;
        if (t.IsGenericParameter || t.Assembly != Library)
            return null;
        var outer = t;
        while (outer.DeclaringType is not null)
            outer = outer.DeclaringType;
        var ns = outer.Namespace;
        if (ns is null)
            return null;   // compiler generated helpers without a namespace
        if (ns == "OpenPEData") return Area.Root;
        if (ns == "OpenPEData.Online") return Area.OnlineCommon;
        if (In(ns, "OpenPEData.Graphics")) return Area.Graphics;
        if (In(ns, "OpenPEData.Internal")) return Area.Internal;
        if (In(ns, "OpenPEData.Blocks.Mc7")) return Area.Mc7;
        if (In(ns, "OpenPEData.Projects.Tia")) return Area.Tia;
        if (In(ns, "OpenPEData.Projects.Step7")) return Area.Step7;
        if (In(ns, "OpenPEData.Online.S7Comm")) return Area.S7Comm;
        if (In(ns, "OpenPEData.Online.S7CommPlus")) return Area.S7CommPlus;
        throw new TestFailure($"{t.FullName}: namespace {ns} belongs to no area");
    }

    [Test]
    public static void NamespacesFollowTheStructure()
    {
        var c = new Check("namespaces");
        foreach (var t in Library.GetTypes())
        {
            if (t.Namespace is null)
                continue;
            AreaOf(t);
            if (t.IsVisible)
                c.True(PublicNamespaces.Contains(t.Namespace), $"{t.FullName} is public in a namespace that is not public");
            if (!t.IsNested)
                c.True(!ReservedTypeNames.Contains(t.Name), $"{t.FullName} is called like a structure level");
        }
        foreach (var t in Library.GetExportedTypes())
        {
            if (t.Namespace == "OpenPEData.Online")
                c.True(typeof(OpenPEDataException).IsAssignableFrom(t), $"{t.FullName}: OpenPEData.Online only holds the common exceptions");
            if (typeof(Exception).IsAssignableFrom(t))
                c.True(typeof(OpenPEDataException).IsAssignableFrom(t), $"{t.FullName} derives from OpenPEDataException");
            // no type of the library that is not public in a public signature
            foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                foreach (var u in SignatureTypes(m).SelectMany(Flatten).Where(u => u.Assembly == Library && !u.IsGenericParameter))
                    c.True(u.IsVisible, $"{t.FullName}.{m.Name} uses {u.FullName}, which is not public");
        }
        c.Done();
    }

    [Test]
    public static void AreasDoNotUseEachOther()
    {
        var c = new Check("area references");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var methods = 0;
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var t in Library.GetTypes())
        {
            if (AreaOf(t) is not { } from)
                continue;
            void Use(Type? used, string where)
            {
                if (used is null)
                    return;
                foreach (var u in Flatten(used))
                {
                    if (AreaOf(u) is not { } to || to == from || Allowed[from].Contains(to))
                        continue;
                    if (seen.Add($"{t.FullName}>{u.FullName}"))
                        c.Fail($"{t.FullName} ({from}) uses {u.FullName} ({to}) in {where}");
                }
            }
            Use(t.BaseType, "base type");
            foreach (var i in t.GetInterfaces())
                Use(i, "interfaces");
            foreach (var m in t.GetMembers(all))
            {
                foreach (var u in SignatureTypes(m))
                    Use(u, m.Name);
                if (m is not MethodBase mb || mb.GetMethodBody() is not { } body)
                    continue;
                methods++;
                foreach (var l in body.LocalVariables)
                    Use(l.LocalType, m.Name);
                foreach (var u in BodyTypes(mb, body))
                    Use(u, m.Name);
            }
            c.True(true, t.FullName!);
        }
        c.True(methods > 1000, "method bodies scanned");
        c.Done();
    }

    /// <summary>Types that may look at the TIA Portal version number: the version itself, the profiles and dialects that
    /// hold what differs per version, and the places that tell or check the version of a file.</summary>
    static readonly string[] VersionAware =
    [
        "OpenPEData.Projects.Tia.TiaVersion",
        "OpenPEData.Projects.Tia.TiaProjectInfo",
        "OpenPEData.Projects.Tia.Format.VersionProfile",
        "OpenPEData.Internal.SimaticMl.SimaticMlDialect",
    ];

    /// <summary>What differs between TIA Portal versions is data in a profile or dialect, never a comparison of version
    /// numbers in the code that reads or writes (no "if (version &lt; V18)" scattered through the readers).</summary>
    [Test]
    public static void VersionsAreComparedOnlyInProfiles()
    {
        var c = new Check("version comparisons");
        var version = typeof(OpenPEData.Projects.Tia.TiaVersion);
        string[] comparing = ["get_Major", "get_Minor", "CompareTo", "Equals", "op_Equality", "op_Inequality", "GetHashCode"];
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var methods = 0;
        foreach (var t in Library.GetTypes())
        {
            var outer = t;
            while (outer.DeclaringType is not null)
                outer = outer.DeclaringType;
            if (VersionAware.Contains(outer.FullName))
                continue;
            foreach (var m in t.GetMembers(all).OfType<MethodBase>())
            {
                if (m.GetMethodBody() is not { } body)
                    continue;
                methods++;
                foreach (var used in BodyMembers(m, body).OfType<MethodBase>())
                    if (used.DeclaringType == version && comparing.Contains(used.Name))
                        c.Fail($"{t.FullName}.{m.Name} compares TIA Portal versions ({used.Name}); put the difference into the version profile");
            }
        }
        c.True(methods > 1000, "method bodies scanned");
        c.Done();
    }

    [Test]
    public static void PublicApiIsTheFixedList()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "public-api.txt");
        Assert.True(File.Exists(file), "public-api.txt is missing");
        var expected = File.ReadAllText(file).Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var actual = PublicApi().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var c = new Check("public API");
        foreach (var line in actual.Except(expected, StringComparer.Ordinal))
            c.Fail("new in the public API: " + line.Trim());
        foreach (var line in expected.Except(actual, StringComparer.Ordinal))
            c.Fail("gone from the public API: " + line.Trim());
        c.True(actual.Length > 100, "API entries");
        c.Done();
    }

    public static void WritePublicApi(string path) => File.WriteAllText(path, PublicApi(), new UTF8Encoding(false));

    /// <summary>Every public type with its public and protected members, one per line, sorted.</summary>
    static string PublicApi()
    {
        var sb = new StringBuilder();
        const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var ns in Library.GetExportedTypes().GroupBy(t => t.Namespace ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.Append("namespace ").Append(ns.Key).Append('\n');
            foreach (var t in ns.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" :
                    typeof(Delegate).IsAssignableFrom(t) ? "delegate" : t.IsAbstract && t.IsSealed ? "static class" :
                    t.IsAbstract ? "abstract class" : t.IsSealed ? "sealed class" : "class";
                var name = t.FullName![(ns.Key.Length == 0 ? 0 : ns.Key.Length + 1)..];
                var bases = new List<string>();
                if (t.BaseType is { } b && b != typeof(object) && b != typeof(ValueType) && b != typeof(Enum) && !typeof(Delegate).IsAssignableFrom(t))
                    bases.Add(Name(b));
                sb.Append("  ").Append(kind).Append(' ').Append(name);
                if (bases.Count > 0)
                    sb.Append(" : ").Append(string.Join(", ", bases));
                sb.Append('\n');
                var lines = new List<string>();
                foreach (var m in t.GetMembers(declared))
                {
                    var line = m switch
                    {
                        FieldInfo f when f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly =>
                            t.IsEnum ? (f.IsSpecialName ? null : $"{f.Name} = {Convert.ToInt64(f.GetRawConstantValue())}") :
                            $"{(f.IsStatic ? "static " : "")}field {Name(f.FieldType)} {f.Name}",
                        ConstructorInfo k when k.IsPublic || k.IsFamily || k.IsFamilyOrAssembly =>
                            k.IsStatic ? null : $"new({Parameters(k)})",
                        MethodInfo mi when (mi.IsPublic || mi.IsFamily || mi.IsFamilyOrAssembly) && (!mi.IsSpecialName || mi.Name.StartsWith("op_", StringComparison.Ordinal)) =>
                            mi.Name.Contains('<') ? null : $"{(mi.IsStatic ? "static " : "")}{Name(mi.ReturnType)} {mi.Name}{Generic(mi)}({Parameters(mi)})",
                        PropertyInfo p when Accessible(p.GetMethod) || Accessible(p.SetMethod) =>
                            $"{((p.GetMethod ?? p.SetMethod)!.IsStatic ? "static " : "")}{Name(p.PropertyType)} {p.Name}" +
                            (p.GetIndexParameters().Length > 0 ? $"[{string.Join(", ", p.GetIndexParameters().Select(x => Name(x.ParameterType)))}]" : "") +
                            $" {{ {(Accessible(p.GetMethod) ? "get; " : "")}{(Accessible(p.SetMethod) ? "set; " : "")}}}",
                        EventInfo e when Accessible(e.AddMethod) => $"event {Name(e.EventHandlerType!)} {e.Name}",
                        _ => null,
                    };
                    if (line is not null)
                        lines.Add(line);
                }
                foreach (var line in lines.Order(StringComparer.Ordinal).Distinct())
                    sb.Append("    ").Append(name).Append(": ").Append(line).Append('\n');
            }
        }
        return sb.ToString();
    }

    static bool Accessible(MethodInfo? m) => m is not null && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly);

    static string Generic(MethodInfo m) => m.IsGenericMethodDefinition ? $"<{string.Join(", ", m.GetGenericArguments().Select(a => a.Name))}>" : "";

    static string Parameters(MethodBase m) => string.Join(", ", m.GetParameters().Select(p =>
        (p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "") + Name(p.ParameterType) + " " + p.Name + (p.HasDefaultValue ? " = " + Default(p) : "")));

    static string Default(ParameterInfo p)
    {
        object? v;
        try
        {
            v = p.RawDefaultValue;
        }
        catch (FormatException)
        {
            return "default";
        }
        return v switch
        {
            null => "null",
            string s => "\"" + s + "\"",
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "",
        };
    }

    static string Name(Type t)
    {
        if (t.IsByRef)
            return Name(t.GetElementType()!);
        if (t.IsArray)
            return Name(t.GetElementType()!) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
        if (t.IsGenericParameter)
            return t.Name;
        if (Nullable.GetUnderlyingType(t) is { } u)
            return Name(u) + "?";
        var name = t.IsNested ? Name(t.DeclaringType!) + "." + t.Name : (t.Namespace is { Length: > 0 } ns ? ns + "." : "") + t.Name;
        if (!t.IsGenericType)
            return name;
        var tick = name.LastIndexOf('`');
        if (tick >= 0)
            name = name[..tick];
        var own = t.GetGenericArguments().Skip(t.IsNested ? t.DeclaringType!.GetGenericArguments().Length : 0).ToList();
        return own.Count == 0 ? name : name + "<" + string.Join(", ", own.Select(Name)) + ">";
    }

    static IEnumerable<Type> SignatureTypes(MemberInfo m) => m switch
    {
        MethodBase mb => mb.GetParameters().Select(p => p.ParameterType).Concat(mb is MethodInfo mi ? [mi.ReturnType] : []),
        PropertyInfo p => [p.PropertyType],
        FieldInfo f => [f.FieldType],
        EventInfo e => e.EventHandlerType is { } h ? [h] : [],
        _ => [],
    };

    static IEnumerable<Type> Flatten(Type t)
    {
        if (t.HasElementType)
            return Flatten(t.GetElementType()!);
        return t.IsGenericType ? t.GetGenericArguments().SelectMany(Flatten).Append(t.GetGenericTypeDefinition()) : [t];
    }

    static readonly Dictionary<short, OpCode> OpCodeTable = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    /// <summary>The types a method body names: owners of called methods and used fields, and type operands.</summary>
    static IEnumerable<Type> BodyTypes(MethodBase m, MethodBody body)
    {
        var result = new List<Type>();
        foreach (var member in BodyMembers(m, body))
        {
            if (member is Type type)
                result.Add(type);
            else if (member.DeclaringType is { } owner)
            {
                result.Add(owner);
                result.AddRange(SignatureTypes(member));
                if (member is MethodBase { IsGenericMethod: true } gm)
                    result.AddRange(gm.GetGenericArguments());
            }
        }
        return result;
    }

    /// <summary>The types, methods and fields a method body refers to.</summary>
    static List<MemberInfo> BodyMembers(MethodBase m, MethodBody body)
    {
        var il = body.GetILAsByteArray()!;
        var module = m.Module;
        var typeArgs = m.DeclaringType is { IsGenericType: true } d ? d.GetGenericArguments() : null;
        var methodArgs = m.IsGenericMethod ? m.GetGenericArguments() : null;
        var result = new List<MemberInfo>();
        for (var i = 0; i < il.Length;)
        {
            short code = il[i++];
            if (code == 0xFE && i < il.Length)
                code = unchecked((short)(0xFE00 | il[i++]));
            if (!OpCodeTable.TryGetValue(code, out var op))
                throw new TestFailure($"{m.DeclaringType!.FullName}.{m.Name}: unknown opcode 0x{code:X}");
            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    break;
                case OperandType.InlineVar:
                    i += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    break;
                case OperandType.InlineSwitch:
                    i += 4 + 4 * BitConverter.ToInt32(il, i);
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    var token = BitConverter.ToInt32(il, i);
                    i += 4;
                    MemberInfo? member;
                    try
                    {
                        member = module.ResolveMember(token, typeArgs, methodArgs);
                    }
                    catch (Exception e) when (e is ArgumentException or BadImageFormatException)
                    {
                        break;
                    }
                    if (member is not null)
                        result.Add(member);
                    break;
                default:
                    i += 4;   // InlineBrTarget, InlineI, InlineString, InlineSig, ShortInlineR
                    break;
            }
        }
        return result;
    }
}
