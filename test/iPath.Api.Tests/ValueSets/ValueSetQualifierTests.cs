using iPath.Infrastructure.ValueSets;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.ValueSets;

// BSQ1: a synthetic CodeSystem supplement with qualifier axes, inherited through the parent hierarchy, and one ValueSet per axis.
public sealed class ValueSetQualifierTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ipath-qualifiers-").FullName;

    public ValueSetQualifierTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "CodeSystem"));
        Directory.CreateDirectory(Path.Combine(_folder, "ValueSet"));
        File.WriteAllText(Path.Combine(_folder, "CodeSystem", "icdo.json"), """
            {"resourceType":"CodeSystem","url":"https://example.test/CodeSystem/icdo","content":"complete","concept":[
              {"code":"C40","property":[{"code":"parent","valueCode":"C40-C41"}]},
              {"code":"C40-C41","property":[{"code":"parent","valueCode":"T"}]},
              {"code":"C40.2","property":[{"code":"parent","valueCode":"C40"}]},
              {"code":"C40.2.470","property":[{"code":"parent","valueCode":"C40.2"}]},
              {"code":"C50","property":[{"code":"parent","valueCode":"C40-C41"}]}
            ]}
            """);
        File.WriteAllText(Path.Combine(_folder, "CodeSystem", "qualifiers.json"), """
            {"resourceType":"CodeSystem","url":"https://example.test/CodeSystem/icdo-qualifiers","content":"supplement",
             "supplements":"https://example.test/CodeSystem/icdo","property":[{"code":"qualifier","type":"code"}],
             "concept":[
               {"code":"C40","property":[{"code":"qualifier","valueCode":"laterality"},{"code":"qualifier","valueCode":"position"}]},
               {"code":"C40.2","property":[{"code":"qualifier","valueCode":"bone-segment"}]},
               {"code":"C50","property":[{"code":"qualifier","valueCode":"laterality"}]}
             ]}
            """);
        File.WriteAllText(Path.Combine(_folder, "ValueSet", "icdo-topo.json"), """
            {"resourceType":"ValueSet","language":"en","title":"Topography",
             "compose":{"include":[{"system":"https://example.test/CodeSystem/icdo","filter":[{"property":"concept","op":"descendent-of","value":"T"}]}]},
             "expansion":{"parameter":[{"name":"displayLanguage","valueString":"en"}],"contains":[
               {"system":"https://example.test/CodeSystem/icdo","code":"C40","display":"Bone"},
               {"system":"https://example.test/CodeSystem/icdo","code":"C40.2","display":"Femur"},
               {"system":"https://example.test/CodeSystem/icdo","code":"C40.2.470","display":"Femur part"},
               {"system":"https://example.test/CodeSystem/icdo","code":"C50","display":"Breast"}
             ]}}
            """);
        QualifierSet("icdo-qual-laterality", "en", "Laterality", [("24028007", "Right")]);
        QualifierSet("icdo-qual-laterality-de", "de", "Seite", [("24028007", "Rechts")]);
        QualifierSet("icdo-qual-position", "en", "Position", [("40415009", "Proximal")]);
        QualifierSet("icdo-qual-bone-segment", "en", "Bone segment", [("43719000", "Epiphysis")]);
    }

    private void QualifierSet(string id, string language, string title, (string Code, string Display)[] items)
    {
        var entries = string.Join(",", items.Select(i => "{\"system\":\"https://example.test/CodeSystem/snomed\",\"code\":\"" + i.Code + "\",\"display\":\"" + i.Display + "\"}"));
        var json = "{\"resourceType\":\"ValueSet\",\"language\":\"" + language + "\",\"title\":\"" + title + "\"," +
            "\"compose\":{\"include\":[{\"system\":\"https://example.test/CodeSystem/snomed\"}]}," +
            "\"expansion\":{\"parameter\":[{\"name\":\"displayLanguage\",\"valueString\":\"" + language + "\"}],\"contains\":[" + entries + "]}}";
        File.WriteAllText(Path.Combine(_folder, "ValueSet", id + ".json"), json);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Qualifiers_InheritedAxes_TitlesAndMembership()
    {
        var catalog = new ValueSetCatalog(NullLogger<ValueSetCatalog>.Instance);
        catalog.Load(_folder);

        var axes = catalog.QualifierAxes("icdo-topo", "C40.2.470", "de");
        axes.Select(a => a.Axis).Should().Equal("laterality", "position", "bone-segment");
        axes[0].Title.Should().Be("Seite");
        axes[0].Options.Should().ContainSingle(o => o.Code == "24028007" && o.System == "https://example.test/CodeSystem/snomed" && o.Display == "Rechts");
        // A concept with no own entry inherits C40; C50 is not under C40 and has only laterality.
        catalog.QualifierAxes("icdo-topo", "C40.2", "en").Select(a => a.Axis).Should().Equal("laterality", "position", "bone-segment");
        catalog.QualifierAxes("icdo-topo", "C50", "en").Select(a => a.Axis).Should().Equal("laterality");
        catalog.ContainsQualifier("laterality", "24028007", "https://example.test/CodeSystem/snomed").Should().BeTrue();
        catalog.ContainsQualifier("laterality", "24028007", "https://wrong.test/system").Should().BeFalse();
        catalog.QualifierTitle("de", "laterality", "24028007", "https://example.test/CodeSystem/snomed").Should().Be("Rechts");
        catalog.QualifierTitle("en", "laterality", "gone", "https://example.test/CodeSystem/snomed").Should().Be("gone");
    }
}
