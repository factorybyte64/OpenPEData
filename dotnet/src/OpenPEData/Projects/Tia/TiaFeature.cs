namespace OpenPEData.Projects.Tia;

/// <summary>A function of TIA Portal that exists only from a certain version on. <see cref="TiaProject.Supports"/> tells
/// whether the version of a project has it, so an empty result can be told apart from one the version cannot have.</summary>
public enum TiaFeature
{
    /// <summary>A default version of a library type (from TIA Portal V17).</summary>
    LibraryTypeDefaultVersion,

    /// <summary>The obsolete state of a library type version.</summary>
    LibraryTypeObsoleteState,

    /// <summary>Users and roles managed in the CPU (UMAC).</summary>
    CpuUserManagement,
}
