namespace iPath.Api.Tests.Infrastructure;

// K1c: the tiny synthetic value-set folder (made-up codes and titles in the FHIR shape; no ICD-O data) every test host loads at startup.
// A test that needs another state sets ValueSets:Folder through ApiFactory.ExtraSettings.
public static class ValueSetFixture
{
    public const string FolderKey = "ValueSets:Folder";

    public static string Folder => Path.Combine(RepositoryPaths.Root, "test", "iPath.Api.Tests", "Fixtures", "ValueSets");

    public const string Morphology = "icdo-morpho";
    public const string MorphologyFive = "icdo-morpho-4";
    public const string Topography = "icdo-topo";
    public const string TopographyBones = "icdo-topo-bones";

    public const string CodeA = "9901/3";
    public const string CodeB = "9902/0";
    public const string CodeNotInSet = "9910/3";
}
