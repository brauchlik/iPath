namespace iPath.Domain.Common;

public enum ValueSetKind
{
    Morphology,
    Topography,
}

// K1c: the ids of the system's default ICD-O-3 value sets (file names in the server's value-set folder, without extension); a community or
// group that chooses none uses these.
public static class ValueSetIds
{
    public const string DefaultMorphology = "icdo-morpho";

    public const string DefaultTopography = "icdo-topo";

    public const int MaxIdLength = 64;

    public static string Default(ValueSetKind kind) => kind == ValueSetKind.Morphology ? DefaultMorphology : DefaultTopography;

    // Group's own id, else the community's, else the default.
    public static string Effective(ValueSetKind kind, string? group, string? community) => group ?? community ?? Default(kind);
}
