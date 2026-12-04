using iPath.Application.ValueSets;
using iPath.Domain.Common;
using iPath.Infrastructure.ValueSets;
using Microsoft.Extensions.Logging;

namespace iPath.Api.Tests.ValueSets;

// K1c, loader rules of the K1c report (project archive) (D1 to D6): the synthetic fixture folder in the FHIR shape, and copies of it with one thing broken.
public sealed class ValueSetLoaderTests : IDisposable
{
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders.Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class ListLogger : ILogger<ValueSetCatalog>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception) + (exception?.ToString() ?? string.Empty)));
        }

        public List<string> Warnings => [.. Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)];
    }

    private static (ValueSetCatalog Catalog, ListLogger Log) Load(string? folder, ValueSetLimits? limits = null)
    {
        var log = new ListLogger();
        var catalog = new ValueSetCatalog(log);
        catalog.Load(folder, limits);
        return (catalog, log);
    }

    private string CopyOfFixture()
    {
        var target = Directory.CreateTempSubdirectory("ipath-valuesets-").FullName;
        _folders.Add(target);
        foreach (var directory in Directory.GetDirectories(ValueSetFixture.Folder, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(ValueSetFixture.Folder, directory)));
        }

        foreach (var file in Directory.GetFiles(ValueSetFixture.Folder, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(ValueSetFixture.Folder, file)));
        }

        return target;
    }

    private static string[] Codes(ValueSetPage? page) => page!.Items.Select(i => i.Code).ToArray();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_Fixture_ListsTheSetsWithKindsLanguagesAndTitlesWithFallback()
    {
        var (catalog, log) = Load(ValueSetFixture.Folder);

        var english = catalog.List("en");
        english.Select(s => s.Id).Should().Equal("icdo-morpho", "icdo-morpho-4", "icdo-topo", "icdo-topo-bones");
        english.Select(s => s.Kind).Should().Equal("morphology", "morphology", "topography", "topography");
        english.Single(s => s.Id == "icdo-morpho").Languages.Should().Equal("de", "en");
        english.Single(s => s.Id == "icdo-morpho-4").Languages.Should().Equal("en");
        catalog.List("de").Single(s => s.Id == "icdo-morpho").Title.Should().Be("Beispiel-Morphologie");
        catalog.List("fr").Single(s => s.Id == "icdo-morpho").Title.Should().Be("Sample morphology set");
        catalog.List("de").Single(s => s.Id == "icdo-morpho-4").Title.Should().Be("Sample morphology set 4");
        log.Warnings.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Morphology_IsFlat_OnlyWellFormedCodesAreListed_TitlesFollowTheLanguage()
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        Codes(catalog.Search("icdo-morpho", null, null, "en", 0, 50)).Should().Equal("9901/3", "9902/0", "9903/1", "9904/2", "9905/6");
        Codes(catalog.Search("icdo-morpho-4", null, null, "en", 0, 50)).Should().Equal("99011/3", "99012/0", "9901A/3");
        catalog.Search("icdo-morpho", null, null, "en", 0, 50)!.Items.Should().OnlyContain(i => i.Pickable && !i.HasChildren);
        var german = catalog.Search("icdo-morpho", null, null, "de", 0, 50)!.Items.ToDictionary(i => i.Code, i => i.Title);
        german["9901/3"].Should().Be("Beispielneoplasie A, maligne");
        german["9903/1"].Should().Be("Sample neoplasm C, uncertain", "an entry without a German title falls back to English");
        german["9905/6"].Should().Be("Sample neoplasm E, metastatic", "a code the German file does not list falls back to English");
        catalog.Search("icdo-morpho", null, null, "fr", 0, 50)!.Items[0].Title.Should().Be("Sample neoplasm A, malignant");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Search_ByCodePrefixAndByTitle_CaseInsensitive_PagedWithATotal()
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        Codes(catalog.Search("icdo-morpho", "9902", null, "en", 0, 50)).Should().Equal("9902/0");
        Codes(catalog.Search("icdo-morpho", "NEOPLASM D", null, "en", 0, 50)).Should().Equal("9904/2");
        Codes(catalog.Search("icdo-morpho", "benign", null, "en", 0, 50)).Should().Equal("9902/0");
        Codes(catalog.Search("icdo-morpho", "neoplasie benig", null, "de", 0, 50)).Should().Equal("9902/0");
        var page = catalog.Search("icdo-morpho", "sample", null, "en", 1, 2)!;
        (page.Total, page.Items.Count).Should().Be((5, 2));
        Codes(catalog.Search("icdo-morpho", "zzz", null, "en", 0, 50)).Should().BeEmpty();
        catalog.Search("icdo-morpho", "990-", null, "en", 0, 50)!.Total.Should().Be(0, "a grouper is no morphology code");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Topography_IsATree_RootsChildrenPickableFlagsAndSearchAtAnyLevelWithPaths()
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        var roots = catalog.Search("icdo-topo", null, null, "en", 0, 50)!.Items;
        roots.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = "C91-C93", Pickable = false, HasChildren = true });
        Codes(catalog.Search("icdo-topo", null, "C91-C93", "en", 0, 50)).Should().Equal("C91", "C92", "C93");
        var children = catalog.Search("icdo-topo", null, "C92", "en", 0, 50)!.Items;
        children.Select(c => (c.Code, c.Pickable, c.HasChildren)).Should().Equal(("C92.0", true, false), ("C92.1", true, false));
        Codes(catalog.Search("icdo-topo", null, "C91", "en", 0, 50)).Should().BeEmpty();
        Codes(catalog.Search("icdo-topo", null, "not-a-code", "en", 0, 50)).Should().BeEmpty();

        var hits = catalog.Search("icdo-topo", "part zero", null, "en", 0, 50)!.Items;
        hits.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = "C92.0", Path = new[] { "Sample region", "Sample site two" } });
        Codes(catalog.Search("icdo-topo", "region", null, "en", 0, 50)).Should().Equal("C91-C93");
        catalog.Search("icdo-topo", "beispielort zwei", null, "de", 0, 50)!.Items.Select(i => i.Code).Should().Equal("C92", "C92.0");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Topography_ASubsetSet_HangsEachCodeUnderItsNearestAncestorInTheSet()
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        Codes(catalog.Search("icdo-topo-bones", null, null, "en", 0, 50)).Should().Equal("C92");
        Codes(catalog.Search("icdo-topo-bones", null, "C92", "en", 0, 50)).Should().Equal("C92.0");
        catalog.Contains("icdo-topo-bones", "C91").Should().BeFalse();
    }

    private ValueSetCatalog CatalogWithFemur()
    {
        var folder = CopyOfFixture();
        var en = Path.Combine(folder, "ValueSet", "icdo-topo.json");
        File.WriteAllText(en, File.ReadAllText(en).Replace("Sample site one", "Femur, shaft"));
        var de = Path.Combine(folder, "ValueSet", "icdo-topo-de.json");
        File.WriteAllText(de, File.ReadAllText(de).Replace("Beispielort eins", "Oberschenkelknochen, Schaft Größe"));
        return Load(folder).Catalog;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("femu", "en", "C91")]
    [InlineData("FEMU", "de", "C91")]
    [InlineData("schenkel", "de", "C91")]
    [InlineData("groesse", "de", "C91")]
    [InlineData("grosse", "de", "C91")]
    [InlineData("GRÖSSE", "en", "C91")]
    [InlineData("oberschenkel", "en", "C91")]
    [InlineData("grösse", "de", "C91")]
    [InlineData("oberschenkelknochen", "en", "C91")]
    [InlineData("femur shaft", "en", "C91")]
    [InlineData("shaft femur", "en", "C91")]
    [InlineData("c91", "en", "C91")]
    [InlineData("C91", "de", "C91")]
    [InlineData("femur skull", "en", null)]
    [InlineData("nothing like it", "de", null)]
    public void Search_Topography_FindsByNameFragmentInAnyLanguageWithoutCaseAccentsOrWordOrder(string query, string language, string? expected)
    {
        var catalog = CatalogWithFemur();

        var codes = Codes(catalog.Search("icdo-topo", query, null, language, 0, 50));

        if (expected is null)
        {
            codes.Should().BeEmpty();
        }
        else
        {
            codes.Should().Contain(expected);
        }
    }

    // FX1: a title typed with a decomposed umlaut (o and U+0308) or with the capital sharp s (U+1E9E) folds like the plain letters.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Schaft Größe", "groesse")]
    [InlineData("Schaft Größe", "grosse")]
    [InlineData("Schaft Größe", "Größe")]
    [InlineData("Schaft GROẞE", "grosse")]
    [InlineData("Schaft GROẞE", "GROẞE")]
    [InlineData("Schaft Größe", "Größe")]
    public void Search_Topography_DecomposedUmlautsAndCapitalSharpS_FoldLikeThePlainLetters(string title, string query)
    {
        var folder = CopyOfFixture();
        var de = Path.Combine(folder, "ValueSet", "icdo-topo-de.json");
        File.WriteAllText(de, File.ReadAllText(de).Replace("Beispielort eins", title));
        var catalog = Load(folder).Catalog;

        Codes(catalog.Search("icdo-topo", query, null, "de", 0, 50)).Should().Contain("C91");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Search_Topography_ATitleInAnotherLanguageStillMatchesAfterTheUserLanguageHits()
    {
        var catalog = CatalogWithFemur();

        Codes(catalog.Search("icdo-topo", "zwei", null, "en", 0, 50)).Should().Equal("C92", "C92.0");
        Codes(catalog.Search("icdo-topo", "part", null, "de", 0, 50)).Should().Equal("C92.0", "C92.1");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Membership_TitlesAndUnknownIds()
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        catalog.Contains("icdo-morpho", "9901/3").Should().BeTrue();
        catalog.Contains("icdo-morpho", "9910/3").Should().BeFalse();
        catalog.Contains("nope", "9901/3").Should().BeFalse();
        catalog.KindOf("icdo-topo").Should().Be(ValueSetKind.Topography);
        catalog.KindOf("nope").Should().BeNull();
        catalog.Titles("icdo-morpho", ["9901/3", "9910/3", "9902/0"], "en")!.Should().BeEquivalentTo(new Dictionary<string, string> { ["9901/3"] = "Sample neoplasm A, malignant", ["9902/0"] = "Sample neoplasm B, benign" });
        catalog.Titles("nope", ["9901/3"], "en").Should().BeNull();
        catalog.Search("nope", null, null, "en", 0, 10).Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Load_NoFolderConfigured_StartsEmptyWithOneWarning(string? folder)
    {
        var (catalog, log) = Load(folder);

        catalog.List("en").Should().BeEmpty();
        catalog.Contains("icdo-morpho", "9901/3").Should().BeFalse();
        log.Warnings.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_FolderMissingOrWithoutTheSubfolders_StartsEmpty_NoCrash()
    {
        var missing = Load(Path.Combine(Path.GetTempPath(), "ipath-does-not-exist-" + Guid.NewGuid().ToString("N")));
        var empty = Directory.CreateTempSubdirectory("ipath-valuesets-").FullName;
        _folders.Add(empty);
        var withoutSubfolders = Load(empty);

        missing.Catalog.List("en").Should().BeEmpty();
        missing.Log.Warnings.Should().ContainSingle();
        withoutSubfolders.Catalog.List("en").Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_Fixture_LogsOneInformationLineWithCountsAndLanguagesOnly()
    {
        var (_, log) = Load(ValueSetFixture.Folder);

        var line = log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information).Which.Message;
        line.Should().Contain("4 value sets").And.Contain("1 code systems").And.Contain("de, en").And.Contain("icdo-topo");
        line.Should().NotContain("Sample").And.NotContain("9901");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_FolderWithoutAnyFiles_WarnsOnceThatTheFilesAreMissing()
    {
        var empty = Directory.CreateTempSubdirectory("ipath-valuesets-").FullName;
        _folders.Add(empty);

        var (catalog, log) = Load(empty);

        catalog.List("en").Should().BeEmpty();
        log.Warnings.Should().ContainSingle().Which.Should().Contain("no ValueSet or CodeSystem files");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("icdo-topo", "en", "Sample site two", "Beispielort zwei")]
    [InlineData("icdo-topo", "de", "Sample site two", "Beispielort zwei")]
    [InlineData("icdo-morpho", "en", "Sample neoplasm A", "Beispielneoplasie A")]
    [InlineData("icdo-morpho", "de", "Sample neoplasm A", "Beispielneoplasie A")]
    public void Search_BothLanguagesOfBothKinds_FindTheSameEntryWhicheverNameIsTyped(string set, string language, string englishName, string germanName)
    {
        var (catalog, _) = Load(ValueSetFixture.Folder);

        var byEnglish = Codes(catalog.Search(set, englishName, null, language, 0, 50));
        var byGerman = Codes(catalog.Search(set, germanName, null, language, 0, 50));

        byEnglish.Should().NotBeEmpty();
        byGerman.Should().Contain(byEnglish.First());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_AMalformedFile_IsSkippedWithOneWarningNamingTheFileNotItsContent_TheRestLoads()
    {
        var folder = CopyOfFixture();
        File.WriteAllText(Path.Combine(folder, "ValueSet", "icdo-topo-de.json"), "{ \"resourceType\": SECRET-MARKER-123 ");

        var (catalog, log) = Load(folder);

        log.Warnings.Should().ContainSingle().Which.Should().Contain("icdo-topo-de.json").And.NotContain("SECRET-MARKER");
        log.Entries.Should().OnlyContain(e => !e.Message.Contains("SECRET-MARKER"));
        catalog.List("en").Select(s => s.Id).Should().Equal("icdo-morpho", "icdo-morpho-4", "icdo-topo", "icdo-topo-bones");
        catalog.List("en").Single(s => s.Id == "icdo-topo").Languages.Should().Equal("en");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_AnOversizedFile_IsSkipped_TheRestLoads()
    {
        var folder = CopyOfFixture();
        var big = Path.Combine(folder, "ValueSet", "icdo-morpho-4.json");
        File.AppendAllText(big, new string(' ', 70_000));

        var (catalog, log) = Load(folder, new ValueSetLimits(64 * 1024, 20_000));

        catalog.KindOf("icdo-morpho-4").Should().BeNull();
        catalog.KindOf("icdo-morpho").Should().NotBeNull();
        log.Warnings.Should().ContainSingle().Which.Should().Contain("icdo-morpho-4.json").And.Contain("too large");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_MoreEntriesThanTheCap_SkipsThatFile_NoPartialSet()
    {
        var (catalog, log) = Load(ValueSetFixture.Folder, new ValueSetLimits(8 * 1024 * 1024, 2));

        catalog.List("en").Select(s => s.Id).Should().Equal("icdo-topo-bones");
        log.Warnings.Should().NotBeEmpty();
        catalog.Contains("icdo-morpho", "9901/3").Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_DuplicateCodeInAFile_SkipsTheWholeFile()
    {
        var folder = CopyOfFixture();
        var path = Path.Combine(folder, "ValueSet", "icdo-morpho.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"9902/0\"", "\"9901/3\""));

        var (catalog, log) = Load(folder);

        catalog.KindOf("icdo-morpho").Should().BeNull("a translation alone never makes a partial set");
        catalog.Contains("icdo-morpho", "9901/3").Should().BeFalse();
        log.Warnings.Should().HaveCount(3);
        log.Warnings.Should().Contain(w => w.Contains("icdo-morpho.json", StringComparison.Ordinal)).And.Contain(w => w.Contains("icdo-morpho-de.json", StringComparison.Ordinal) && w.Contains("base file", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_SecondFileWithTheSameIdAndLanguage_IsSkipped_TheBaseFileIsKept()
    {
        var folder = CopyOfFixture();
        var directory = Path.Combine(folder, "ValueSet");
        File.Copy(Path.Combine(directory, "icdo-morpho-de.json"), Path.Combine(directory, "icdo-morpho-en.json"));
        var english = File.ReadAllText(Path.Combine(directory, "icdo-morpho-en.json")).Replace("\"valueString\": \"de\"", "\"valueString\": \"en\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(directory, "icdo-morpho-en.json"), english);

        var (catalog, log) = Load(folder);

        log.Warnings.Should().ContainSingle().Which.Should().Contain("icdo-morpho-en.json").And.Contain("duplicate");
        catalog.Titles("icdo-morpho", ["9901/3"], "en")!["9901/3"].Should().Be("Sample neoplasm A, malignant", "the base file wins");
        catalog.Titles("icdo-morpho", ["9901/3"], "de")!["9901/3"].Should().Be("Beispielneoplasie A, maligne");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_ALanguageFileNeverAddsCodesTheBaseDoesNotHold()
    {
        var folder = CopyOfFixture();
        var path = Path.Combine(folder, "ValueSet", "icdo-morpho-de.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"9903/1\"", "\"9910/3\"", StringComparison.Ordinal));

        var (catalog, _) = Load(folder);

        catalog.Contains("icdo-morpho", "9910/3").Should().BeFalse();
        catalog.Search("icdo-morpho", null, null, "en", 0, 50)!.Total.Should().Be(5);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_OnlyJsonFilesDirectlyInTheTwoSubfolders_NothingElseIsRead()
    {
        var folder = CopyOfFixture();
        var directory = Path.Combine(folder, "ValueSet");
        File.Copy(Path.Combine(directory, "icdo-morpho.json"), Path.Combine(directory, "extra.txt"));
        File.Copy(Path.Combine(directory, "icdo-morpho.json"), Path.Combine(directory, "upper.JSON"));
        File.Copy(Path.Combine(directory, "icdo-morpho.json"), Path.Combine(directory, "other.jsonx"));
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        File.Copy(Path.Combine(directory, "icdo-morpho.json"), Path.Combine(directory, "nested", "deep.json"));
        File.Copy(Path.Combine(directory, "icdo-morpho.json"), Path.Combine(folder, "outside.json"));

        var (catalog, log) = Load(folder);

        catalog.List("en").Select(s => s.Id).Should().Equal("icdo-morpho", "icdo-morpho-4", "icdo-topo", "icdo-topo-bones");
        log.Warnings.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_AValueSetWithoutAKnownKind_OrOfAnotherResourceType_IsSkipped()
    {
        var folder = CopyOfFixture();
        var directory = Path.Combine(folder, "ValueSet");
        var text = File.ReadAllText(Path.Combine(directory, "icdo-morpho.json"));
        File.WriteAllText(Path.Combine(directory, "no-kind.json"), text.Replace("\"value\": \"M\"", "\"value\": \"X\""));
        File.WriteAllText(Path.Combine(directory, "wrong-type.json"), text.Replace("\"resourceType\": \"ValueSet\"", "\"resourceType\": \"Other\""));

        var (catalog, log) = Load(folder);

        catalog.KindOf("no-kind").Should().BeNull();
        catalog.KindOf("wrong-type").Should().BeNull();
        log.Warnings.Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_NeverLogsFileContent_NotEvenOfAValidFile()
    {
        var (_, log) = Load(ValueSetFixture.Folder);

        log.Entries.Should().OnlyContain(e => !e.Message.Contains("Sample") && !e.Message.Contains("9901"));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("ValueSet", "icdo-topo-de.json", "\"Beispielort eins\"", "icdo-topo-de.json")]
    [InlineData("ValueSet", "icdo-morpho-4.json", "\"99011/3\"", "icdo-morpho-4.json")]
    [InlineData("CodeSystem", "sample.json", "\"https://example.test/CodeSystem/sample\"", "sample.json")]
    public void Load_ALoneSurrogateEscape_SkipsOnlyThatFile_TheRestLoads(string folderName, string file, string target, string named)
    {
        var folder = CopyOfFixture();
        var path = Path.Combine(folder, folderName, file);
        var text = File.ReadAllText(path);
        text.Should().Contain(target);
        File.WriteAllText(path, text.Replace(target, "\"\\uD800\"", StringComparison.Ordinal));

        var (catalog, log) = Load(folder);

        log.Warnings.Should().ContainSingle(w => w.Contains(named, StringComparison.Ordinal) && w.Contains("not valid JSON", StringComparison.Ordinal));
        log.Entries.Should().OnlyContain(e => !e.Message.Contains("uD800", StringComparison.OrdinalIgnoreCase) && !e.Message.Contains("incomplete", StringComparison.OrdinalIgnoreCase));
        catalog.KindOf("icdo-morpho").Should().Be(ValueSetKind.Morphology);
        catalog.KindOf("icdo-topo").Should().Be(ValueSetKind.Topography);
        catalog.Contains("icdo-morpho", "9901/3").Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_AFileWithAUtf8Bom_IsRead()
    {
        var folder = CopyOfFixture();
        var path = Path.Combine(folder, "ValueSet", "icdo-topo-bones.json");
        File.WriteAllBytes(path, [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. File.ReadAllBytes(path)]);

        var (catalog, log) = Load(folder);

        catalog.KindOf("icdo-topo-bones").Should().Be(ValueSetKind.Topography);
        log.Warnings.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_CyclesInTheParentLinks_NeverMakeACodeItsOwnChildOrUnreachable()
    {
        var folder = CopyOfFixture();
        var concept = (string code, string parent) => $"{{\"code\":\"{code}\",\"property\":[{{\"code\":\"parent\",\"valueCode\":\"{parent}\"}}]}}";
        File.WriteAllText(
            Path.Combine(folder, "CodeSystem", "sample.json"),
            "{\"resourceType\":\"CodeSystem\",\"url\":\"https://example.test/CodeSystem/sample\",\"concept\":["
            + string.Join(',', concept("C92", "C92"), concept("C91", "C93"), concept("C93", "C91"), concept("C92.0", "C92"), concept("C92.1", "C92")) + "]}");

        var (catalog, _) = Load(folder);

        var seen = new List<string>();
        var queue = new Queue<string?>([null]);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var item in catalog.Search("icdo-topo", null, parent, "en", 0, 50)!.Items)
            {
                item.Code.Should().NotBe(parent, "no code is its own child");
                seen.Add(item.Code);
                queue.Enqueue(item.Code);
            }
        }

        seen.Should().BeEquivalentTo("C91-C93", "C91", "C92", "C92.0", "C92.1", "C93");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_ACodeSystemOverTheEntryCap_IsSkipped_TheSetsLoadFlat()
    {
        var (catalog, log) = Load(ValueSetFixture.Folder, new ValueSetLimits(8 * 1024 * 1024, 6));

        log.Warnings.Should().Contain(w => w.Contains("sample.json", StringComparison.Ordinal));
        catalog.Search("icdo-topo", null, null, "en", 0, 50)!.Total.Should().Be(6, "without the hierarchy every code is a root");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Load_ADefaultSetThatDidNotLoad_IsWarnedAboutOnce()
    {
        var folder = CopyOfFixture();
        File.Delete(Path.Combine(folder, "ValueSet", "icdo-topo.json"));

        var (_, log) = Load(folder);

        log.Warnings.Should().Contain(w => w.Contains("icdo-topo", StringComparison.Ordinal) && w.Contains("default", StringComparison.Ordinal));
    }
}
