using System.Collections.Immutable;

namespace OpenPEData.Projects.Tia.Format;

/// <summary>What differs between TIA Portal versions, as data: the metamodel record and the embedded data files. The
/// extensions .apNN/.zapNN/.alNN/.zalNN (.apNN_n for a minor version) carry the version number and are recognized for
/// any version (TiaProjectInfo). One profile per supported version, added only together with test projects of that
/// version (a "V22 = V21" profile without evidence is worse than UnsupportedVersionException). The decoding tables (Attrs.ExpandoCodes, Hmi.PropertyNames,
/// Code.Operators ...) are V21 findings; they move into the profile as soon as a version is shown to differ.</summary>
internal sealed record VersionProfile(
    TiaVersion Version,
    string MetamodelKey,
    uint MetamodelTypeId,
    string EnumsResource,
    ImmutableHashSet<TiaFeature> Features)
{
    /// <summary>How the "Generate source from blocks" of this version writes a source.</summary>
    public SourceFormat Sources { get; init; } = SourceFormat.V21;

    /// <summary>The SimaticML dialect of the version's Openness (sources of LAD, FBD and GRAPH blocks, tag tables).</summary>
    public Internal.SimaticMl.SimaticMlDialect SimaticMl { get; init; } = Internal.SimaticMl.SimaticMlDialect.V21;

    /// <summary>True if sources can be written for this version: its SimaticML dialect is its own, taken from its exports.</summary>
    public bool WritesSources => SimaticMl.Engineering == Version.ToString();

    /// <summary>False for a version whose WinCC Unified devices have no test projects: they are read like V21 and the
    /// project gets a warning.</summary>
    public bool UnifiedVerified { get; init; } = true;

    public static readonly VersionProfile V21 = new(new TiaVersion(21), "0000:0007:1", 0x00070000, "OpenPEData.Projects.Tia.Data.V21.unified_enums.json",
        [TiaFeature.LibraryTypeDefaultVersion, TiaFeature.LibraryTypeObsoleteState, TiaFeature.CpuUserManagement]);

    /// <summary>TIA Portal V21.1: same metamodel record and decoding as V21 (a project of the version with a PLC and a
    /// WinCC Unified panel, 2026-12); the changed definitions of its metamodel only add attributes, relations and
    /// enumeration values. The WinCC Unified enums are those of V21 (compared with Openness of both versions). SimaticML
    /// namespaces as V21, engineering version "V21.1"; STL comments as V18.</summary>
    public static readonly VersionProfile V21_1 = V21 with
    {
        Version = new TiaVersion(21, 1),
        SimaticMl = Internal.SimaticMl.SimaticMlDialect.V21_1,
        Sources = SourceFormat.V18,
    };

    /// <summary>TIA Portal V20: same metamodel record and decoding as V21, evidenced by test projects of the version
    /// (PLC, WinCC Unified, libraries, hardware; 2026-11 and 2026-12). The WinCC Unified enums are those of V21 until a
    /// project of the version shows a difference. STL comments as V18; SimaticML namespaces as V21.</summary>
    public static readonly VersionProfile V20 = V21 with
    {
        Version = new TiaVersion(20),
        Sources = SourceFormat.V18,
        SimaticMl = Internal.SimaticMl.SimaticMlDialect.V20,
    };

    /// <summary>TIA Portal V19: as V20 (test projects of the version, 2026-11 and 2026-12); sources and SimaticML as V19
    /// writes them (GRAPH namespace v5).</summary>
    public static readonly VersionProfile V19 = V20 with
    {
        Version = new TiaVersion(19),
        SimaticMl = Internal.SimaticMl.SimaticMlDialect.V19,
    };

    /// <summary>TIA Portal V18: same metamodel record and decoding as V21 (test projects of the version, 2026-12). No obsolete
    /// state of library type versions and no user management in the CPU; sources as V18 writes them. WinCC Unified devices
    /// of V16 to V18 are not part of the test projects.</summary>
    public static readonly VersionProfile V18 = V21 with
    {
        Version = new TiaVersion(18),
        Features = [TiaFeature.LibraryTypeDefaultVersion],
        Sources = SourceFormat.V18,
        UnifiedVerified = false,
        SimaticMl = Internal.SimaticMl.SimaticMlDialect.V18,
    };

    /// <summary>TIA Portal V17: as V18 (test projects of the version, 2026-12).</summary>
    public static readonly VersionProfile V17 = V18 with { Version = new TiaVersion(17), SimaticMl = Internal.SimaticMl.SimaticMlDialect.V17 };

    /// <summary>TIA Portal V16: as V17, but library types have no default version (test projects of the version, 2026-12).</summary>
    public static readonly VersionProfile V16 = V17 with { Version = new TiaVersion(16), Features = [], SimaticMl = Internal.SimaticMl.SimaticMlDialect.V16 };

    /// <summary>All profiles, oldest first; TiaVersion.Supported is derived from it.</summary>
    public static readonly ImmutableArray<VersionProfile> All = [V16, V17, V18, V19, V20, V21, V21_1];

    /// <summary>Profiles of versions whose support is being completed: they are used with OpenOptions.AllowUnknownVersion
    /// and are not part of TiaVersion.Supported until every test of the version passes.</summary>
    public static readonly ImmutableArray<VersionProfile> InPreparation = [];

    public static VersionProfile? For(TiaVersion v) => All.FirstOrDefault(p => p.Version == v);

    /// <summary>The profile of a supported version or of one in preparation.</summary>
    public static VersionProfile? ForReading(TiaVersion v) => For(v) ?? InPreparation.FirstOrDefault(p => p.Version == v);

    /// <summary>True if projects of this version can have the function.</summary>
    public bool Supports(TiaFeature feature) => Features.Contains(feature);

    /// <summary>Profile of the newest supported version (used for an unknown version with AllowUnknownVersion).</summary>
    public static VersionProfile Newest => All[^1];
}

/// <summary>What differs in the sources a TIA Portal version generates ("Generate source from blocks"), found by comparing
/// the sources TIA Portal generated for the same samples in each version.</summary>
/// <param name="StlBlankBeforeCommentSemicolon">an STL statement with a comment ends " ;//comment" (V21) instead of
/// ";//comment" (V16 to V20, V21.1)</param>
internal sealed record SourceFormat(bool StlBlankBeforeCommentSemicolon)
{
    public static readonly SourceFormat V21 = new(true);
    public static readonly SourceFormat V18 = new(false);
}
