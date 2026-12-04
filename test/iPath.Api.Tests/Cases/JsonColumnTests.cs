using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// META1: the content fields of a case, a document and a community are one json column each. Break checks (each turns a
// test red): store DescriptionFormat as a number (Case_DescriptionFormat...); drop a field from a record (the round
// trips); search the description with a provider-specific translation (Search_Description...).
public abstract class JsonColumnTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repeat(char c, int length) => new(c, length);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Case_Content_RoundTripsEveryFieldAtItsMaximumWithUmlautsAndEmoji()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var now = _factory.Time.GetUtcNow();
        var html = "<p>Grösse Müller \U0001F600</p>" + Repeat('x', Case.DescriptionMaxLength - 40);
        var values = new CaseValues(
            "Titel Äöü",
            Repeat('A', Case.AccessionNoMaxLength),
            html,
            DescriptionFormat.LegacyHtml,
            Repeat('T', Case.CaseTypeMaxLength),
            Repeat('B', Case.BodySiteCodeMaxLength),
            "Größe \U0001F600" + Repeat('S', Case.SubtitleMaxLength - 8));
        var legacy = new LegacyCaseFields(Repeat('L', Case.LegacyTypeMaxLength), true, true);
        var created = Case.Import(Guid.CreateVersion7(), group, scene.Ids[D1Role.Owner], values, legacy, CaseState.Published, now, 424242, now).Value;
        await _factory.SaveAsync(db => db.Cases.Add(created), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id, Ct));

        loaded.Content.Should().BeEquivalentTo(created.Content);
        loaded.Description.Should().Be(html);
        loaded.AccessionNo.Should().HaveLength(Case.AccessionNoMaxLength);
        loaded.CaseType.Should().HaveLength(Case.CaseTypeMaxLength);
        loaded.BodySiteCode.Should().HaveLength(Case.BodySiteCodeMaxLength);
        loaded.LegacyType.Should().HaveLength(Case.LegacyTypeMaxLength);
        loaded.Subtitle.Should().HaveLength(Case.SubtitleMaxLength).And.StartWith("Größe \U0001F600");
        loaded.DescriptionFormat.Should().Be(DescriptionFormat.LegacyHtml);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Case_EditedLegacyDescription_KeepsTheOriginalInContent()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var now = _factory.Time.GetUtcNow();
        var values = new CaseValues("Legacy", null, "<p>old</p>", DescriptionFormat.LegacyHtml, null, null);
        var created = Case.Import(Guid.CreateVersion7(), group, scene.Ids[D1Role.Owner], values, LegacyCaseFields.None, CaseState.Published, now, 424243, now).Value;
        created.Edit("Legacy", null, null, "new \U0001F600 text", now).IsSuccess.Should().BeTrue();
        await _factory.SaveAsync(db => db.Cases.Add(created), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id, Ct));

        loaded.Description.Should().Be("new \U0001F600 text");
        loaded.DescriptionFormat.Should().Be(DescriptionFormat.Plain);
        loaded.LegacyDescriptionHtml.Should().Be("<p>old</p>");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Case_NullAndEmptyFields_ReadBackAsNull()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var created = (await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Draft, Ct, description: "   ")).Id;
        var other = Case.StartDraft(Guid.CreateVersion7(), group, scene.Ids[D1Role.Owner], new CaseValues("N", "", null, DescriptionFormat.Plain, " ", null), _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.Cases.Add(other), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == created || c.Id == other.Id).ToListAsync(Ct));

        loaded.Should().OnlyContain(c => c.Description == null);
        loaded.Single(c => c.Id == other.Id).Should().Match<Case>(c => c.AccessionNo == null && c.CaseType == null && c.BodySiteCode == null && c.LegacyType == null && c.LegacyDescriptionHtml == null);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(DescriptionFormat.Plain, "Plain")]
    [InlineData(DescriptionFormat.LegacyHtml, "LegacyHtml")]
    public async Task Case_DescriptionFormat_IsStoredByNameNeverANumber(DescriptionFormat format, string name)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var created = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, "text", format);

        var json = await ReadJsonAsync<Case>(created.Id, "Content");

        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("DescriptionFormat").GetString().Should().Be(name);
        document.RootElement.GetProperty("Description").GetString().Should().Be("text");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Document_Metadata_RoundTripsAtItsMaximumAndMagnificationIsNullByDefault()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var file = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), owner.Id, null, 0, null).Value;
        file.EditStoredFile(Repeat('T', CaseDocument.TitleMaxLength), "Größe \U0001F600" + Repeat('d', CaseDocument.DescriptionMaxLength - 10), Repeat('S', CaseDocument.StainMaxLength)).IsSuccess.Should().BeTrue();
        var slide = CaseDocument.ExternalSlide(Guid.CreateVersion7(), owner.Id, null, 1, "Slide", "https://slides.example.test/a?b=ü", null).Value;
        var plain = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), owner.Id, null, 2, null).Value;
        await _factory.SaveAsync(db => db.CaseDocuments.AddRange(file, slide, plain), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().Where(d => d.CaseId == owner.Id).ToListAsync(Ct));

        loaded.Should().OnlyContain(d => d.Magnification == null);
        loaded.Single(d => d.Id == file.Id).Metadata.Should().BeEquivalentTo(file.Metadata);
        loaded.Single(d => d.Id == file.Id).Title.Should().HaveLength(CaseDocument.TitleMaxLength);
        loaded.Single(d => d.Id == slide.Id).Should().Match<CaseDocument>(d => d.Url == slide.Url && d.Host == "slides.example.test");
        var empty = loaded.Single(d => d.Id == plain.Id);
        (empty.Title, empty.Description, empty.Stain, empty.Url, empty.Host).Should().Be((null, null, null, null, null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Document_Magnification_PersistsAndReadsBack()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var file = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), owner.Id, null, 0, null).Value;
        file.EditStoredFile("t", null).IsSuccess.Should().BeTrue();
        typeof(CaseDocument).GetProperty(nameof(CaseDocument.Metadata))!.SetValue(file, file.Metadata with { Magnification = "40x µm" });
        await _factory.SaveAsync(db => db.CaseDocuments.Add(file), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.Id == file.Id, Ct));

        loaded.Magnification.Should().Be("40x µm");
        loaded.Title.Should().Be("t");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_Settings_RoundTripDescriptionPortalTextAndFlagsNextToTheOtherSettings()
    {
        var portal = "Willkommen \U0001F600 Ünder " + Repeat('p', Community.PortalTextMaxLength - 30);
        var values = new CommunityValues(TestCommunitiesName(), Repeat('d', Community.DescriptionMaxLength), TestCommunitiesSlug(), portal, true);
        var community = Community.Create(Guid.CreateVersion7(), values, _factory.Time.GetUtcNow()).Value;
        community.SetFoldersAllowed(true);
        await _factory.SaveAsync(db => db.Communities.Add(community), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == community.Id, Ct));

        loaded.Description.Should().HaveLength(Community.DescriptionMaxLength);
        loaded.PortalText.Should().Be(portal);
        loaded.AcceptsRegistrations.Should().BeTrue();
        loaded.FoldersAllowed.Should().BeTrue();
        loaded.Settings.Should().BeEquivalentTo(community.Settings);
        loaded.Version.Should().Be(community.Version);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_EditThenReadBack_OtherSettingsSurvive()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Json edit", acceptsRegistrations: false);
        await _factory.SaveAsync(
            db => db.Communities.Single(c => c.Id == community.Id).SetStorageProfile("default", _factory.Time.GetUtcNow()),
            Ct);

        await _factory.SaveAsync(
            db =>
            {
                var tracked = db.Communities.Single(c => c.Id == community.Id);
                tracked.Edit(new CommunityValues(tracked.Name, "Neu", tracked.Slug, "Portal", true), _factory.Time.GetUtcNow());
            },
            Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == community.Id, Ct));
        loaded.Description.Should().Be("Neu");
        loaded.PortalText.Should().Be("Portal");
        loaded.AcceptsRegistrations.Should().BeTrue();
        loaded.StorageProfile.Should().Be("default");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("MÜLLER", 1)]
    [InlineData("müller", 1)]
    [InlineData("\U0001F600", 1)]
    [InlineData("grosse", 1)]
    [InlineData("gibtesnicht", 0)]
    public async Task Search_Description_FindsUmlautsAndEmojiAndIgnoresCasesWithoutIt(string term, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, "Grosse Müller \U0001F600 Läsion", title: "Eins");
        await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, null, title: "Zwei");
        await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, "", title: "Drei");

        var page = await scene.Clients[D1Role.Member].GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=100&search={Uri.EscapeDataString(term)}", JsonOptions, Ct);

        page!.Items.Should().HaveCount(expected);
        page.TotalCount.Should().Be(expected);
    }

    private static string TestCommunitiesName() => TestCommunities.NewName("Json");

    private static string TestCommunitiesSlug() => TestCommunities.NewSlug();

#pragma warning disable EF1002
    private Task<string> ReadJsonAsync<T>(Guid id, string member) =>
        _factory.WithDbContextAsync(async db =>
        {
            var type = db.Model.FindEntityType(typeof(T))!;
            var table = type.GetTableName()!;
            var store = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, type.GetSchema());
            var column = type.FindComplexProperty(member)!.ComplexType.GetContainerColumnName()!;
            var idColumn = type.FindProperty("Id")!.GetColumnName(store)!;
            return await db.Database.SqlQueryRaw<string>($"SELECT CAST(\"{column}\" AS text) AS \"Value\" FROM \"{table}\" WHERE \"{idColumn}\" = {{0}}", id).SingleAsync(Ct);
        });
#pragma warning restore EF1002

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteJsonColumnTests(SqliteApiFactory factory) : JsonColumnTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresJsonColumnTests(PostgresApiFactory factory) : JsonColumnTests(factory), IClassFixture<PostgresApiFactory>;
