using System.Collections.Immutable;
using System.Xml.Linq;

namespace OpenPEData.Internal.SimaticMl;

/// <summary>The SimaticML dialect of one TIA Portal version: the engineering version and the namespace versions that
/// Openness of that version writes in its exports and reads on import. Each dialect is taken from exports of that
/// version (V16, V17, V18: Openness exports of the version's own test projects; V21: the V21 test projects; V21.1:
/// exports of a project of that version, with the namespaces of V21). Used by the writers of project sources
/// (Projects.Tia) and of uploaded blocks (Online.S7CommPlus), so both name a target version the same way without using
/// each other's types.</summary>
internal sealed record SimaticMlDialect(
    int Version,
    int Interface,
    int FlgNet,
    int StatementList,
    int StructuredText,
    int Graph,
    int Minor = 0)
{
    const string Base = "http://www.siemens.com/automation/Openness/SW/";

    /// <summary>True if blocks and data types carry the attribute Namespace (V18 and later); the import of V16 and V17
    /// refuses it.</summary>
    public bool BlockNamespace => Version >= 18;

    /// <summary>True if the fixed comments of the step and transition instances of a GRAPH FB are marked Informative (V20
    /// and later); the import of these versions refuses them unmarked, the exports up to V19 do not mark them.</summary>
    public bool GraphStepCommentsInformative => Version >= 20;

    /// <summary>True if the motion control OBs (MC_Servo, MC_Interpolator, MC_LookAhead) carry header attributes (author,
    /// family, name, version; up to V20); V21 does not export them and its import refuses them.</summary>
    public bool MotionObHeader => Version < 21;

    public static readonly SimaticMlDialect V16 = new(16, Interface: 4, FlgNet: 4, StatementList: 4, StructuredText: 3, Graph: 5);
    public static readonly SimaticMlDialect V17 = V16 with { Version = 17, Interface = 5 };
    public static readonly SimaticMlDialect V18 = V17 with { Version = 18 };
    public static readonly SimaticMlDialect V21 = new(21, Interface: 5, FlgNet: 5, StatementList: 5, StructuredText: 4, Graph: 6);
    public static readonly SimaticMlDialect V21_1 = V21 with { Minor = 1 };
    public static readonly SimaticMlDialect V20 = V21 with { Version = 20 };
    public static readonly SimaticMlDialect V19 = V21 with { Version = 19, Graph = 5 };

    /// <summary>All dialects with evidence, oldest first.</summary>
    public static readonly ImmutableArray<SimaticMlDialect> All = [V16, V17, V18, V19, V20, V21, V21_1];

    /// <summary>The dialect of the TIA Portal version, null if there is none with evidence.</summary>
    public static SimaticMlDialect? For(int version, int minor = 0) => All.FirstOrDefault(d => d.Version == version && d.Minor == minor);

    /// <summary>Value of Document/Engineering/@version, e.g. "V21" or "V21.1".</summary>
    public string Engineering => Minor == 0 ? $"V{Version}" : $"V{Version}.{Minor}";

    public XNamespace InterfaceNs => Base + "Interface/v" + Interface;
    public XNamespace FlgNetNs => Base + "NetworkSource/FlgNet/v" + FlgNet;
    public XNamespace StatementListNs => Base + "NetworkSource/StatementList/v" + StatementList;
    public XNamespace StructuredTextNs => Base + "NetworkSource/StructuredText/v" + StructuredText;
    public XNamespace GraphNs => Base + "NetworkSource/Graph/v" + Graph;

    /// <summary>The dialect the writers build their elements in; <see cref="From"/> moves them into another one.</summary>
    public static SimaticMlDialect Canonical => V21;

    /// <summary>Copy of an element tree written in the <see cref="Canonical"/> dialect, with its namespaces in this
    /// dialect. The V16, V17 and V18 exports of the test projects differ from V21 only in the namespace versions.</summary>
    public XElement From(XElement canonical)
    {
        if (this == Canonical)
            return canonical;
        var map = new Dictionary<XNamespace, XNamespace>
        {
            [Canonical.InterfaceNs] = InterfaceNs, [Canonical.FlgNetNs] = FlgNetNs, [Canonical.StatementListNs] = StatementListNs,
            [Canonical.StructuredTextNs] = StructuredTextNs, [Canonical.GraphNs] = GraphNs,
        };
        XElement Move(XElement e) => new(map.TryGetValue(e.Name.Namespace, out var ns) ? ns + e.Name.LocalName : e.Name,
            e.Attributes().Where(a => !a.IsNamespaceDeclaration), e.Nodes().Select(n => n is XElement x ? Move(x) : n));
        return Move(canonical);
    }

    /// <summary>&lt;Document&gt;&lt;Engineering version="Vnn"/&gt;body&lt;/Document&gt;.</summary>
    public XElement Document(params object[] body) =>
        new("Document", new XElement("Engineering", new XAttribute("version", Engineering)), body);
}
