using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// V1a, "Edit image": the optional title and description of one stored file, by whoever may edit the case, audited with the field
// names only.
public abstract class DocumentEditTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<D1Role, HttpStatusCode> Roles() => new()
    {
        { D1Role.Owner, HttpStatusCode.OK },
        { D1Role.Moderator, HttpStatusCode.OK },
        { D1Role.CommunityAdmin, HttpStatusCode.OK },
        { D1Role.SystemAdmin, HttpStatusCode.OK },
        { D1Role.SecondMember, HttpStatusCode.Forbidden },
        { D1Role.NonMember, HttpStatusCode.NotFound },
        { D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task Edit_PerRole_OnlyWhoMayEditTheCase(D1Role role, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);

        var response = await scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = "Ki-67 hot spot", description = "Left lobe" }, Ct);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await StoredAsync(image);
        (stored.Title, stored.Description).Should().Be(expected == HttpStatusCode.OK ? ("Ki-67 hot spot", "Left lobe") : (null, null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_TitleAndDescription_ShownOnTheDocumentAndAuditedWithFieldNamesOnly()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);
        var version = (await scene.DetailsAsync(D1Role.Owner, caseId, Ct)).Version;

        var response = await scene.Clients[D1Role.Owner].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = "  Secret patient name  ", description = " Secret text " }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<DocumentTextDto>(JsonOptions, Ct)).Should().Be(new DocumentTextDto("Secret patient name", "Secret text"));
        var details = await scene.DetailsAsync(D1Role.Member, caseId, Ct);
        var node = details.Documents.Single(d => d.Id == image);
        (node.Title, node.Description).Should().Be(("Secret patient name", "Secret text"));
        details.Version.Should().Be(version, "a title is no structural change");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == caseId.ToString() && a.Action == "DocumentEdited").ToListAsync(Ct));
        var entry = audit.Should().ContainSingle().Subject;
        entry.Payload.Should().Be($"{{\"DocumentId\":\"{image}\",\"Fields\":[\"Title\",\"Description\"]}}");
        entry.Payload.Should().NotContain("Secret");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_BlankValues_ClearBothAndASecondIdenticalEditWritesNoAudit()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);
        var owner = scene.Clients[D1Role.Owner];
        await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = "T", description = "D" }, Ct);

        var cleared = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = " ", description = (string?)null }, Ct);
        var again = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = (string?)null, description = "" }, Ct);

        cleared.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await StoredAsync(image);
        (stored.Title, stored.Description).Should().Be((null, null));
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().CountAsync(a => a.ObjectId == caseId.ToString() && a.Action == "DocumentEdited", Ct));
        audit.Should().Be(2, "the set and the clear; the repeat changed nothing");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseDocument.TitleMaxLength + 1, 0, "Document.TitleLength")]
    [InlineData(0, CaseDocument.DescriptionMaxLength + 1, "Document.DescriptionLength")]
    public async Task Edit_TooLong_400WithTheCodeAndNothingChanged(int titleLength, int descriptionLength, string code)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);

        var response = await scene.Clients[D1Role.Owner].PutAsJsonAsync(
            $"/api/cases/{caseId}/documents/{image}",
            new { title = new string('t', titleLength), description = new string('d', descriptionLength) },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await StoredAsync(image)).Title.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_ADocumentThatIsNoStoredFileOrBelongsToAnotherCase_404()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, _) = await PublishedWithImageAsync(scene);
        var (_, otherImage) = await PublishedWithImageAsync(scene);
        var folder = await _factory.AddFolderAsync(caseId, 5, "Folder", Ct);
        var owner = scene.Clients[D1Role.Owner];

        var onFolder = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{folder.Id}", new { title = "x" }, Ct);
        var onOther = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{otherImage}", new { title = "x" }, Ct);
        var unknown = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{Guid.NewGuid()}", new { title = "x" }, Ct);

        new[] { onFolder.StatusCode, onOther.StatusCode, unknown.StatusCode }.Should().AllBeEquivalentTo(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_OnARemovedCase_409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);
        await _factory.WithDbContextAsync(async db =>
        {
            (await db.Cases.SingleAsync(c => c.Id == caseId, Ct)).Remove("Test removal", _factory.Time.GetUtcNow());
            return await db.SaveChangesAsync(Ct);
        });

        var response = await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = "x" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StoredAsync(image)).Title.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task EditStain_PerRole_OnlyWhoMayEditTheCase(D1Role role, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);

        var response = await scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = "p120" }, Ct);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await StoredAsync(image)).Stain.Should().Be(expected == HttpStatusCode.OK ? "p120" : null);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditStain_SetShownCleanedAndClearedByBlank()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);
        var owner = scene.Clients[D1Role.Owner];

        var set = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = "  Ki​-67‮ " }, Ct);

        (await set.Content.ReadFromJsonAsync<DocumentTextDto>(JsonOptions, Ct))!.Stain.Should().Be("Ki-67");
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Documents.Single(d => d.Id == image).Stain.Should().Be("Ki-67");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().SingleAsync(a => a.ObjectId == caseId.ToString() && a.Action == "DocumentEdited", Ct));
        audit.Payload.Should().Be($"{{\"DocumentId\":\"{image}\",\"Fields\":[\"Stain\"]}}");

        await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = " " }, Ct);
        (await StoredAsync(image)).Stain.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditStain_OmittedLeavesItUnchangedExplicitNullClears()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);
        var owner = scene.Clients[D1Role.Owner];
        await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = "p120" }, Ct);

        var titleOnly = await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { title = "Left lobe" }, Ct);

        titleOnly.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredAsync(image)).Stain.Should().Be("p120");
        (await titleOnly.Content.ReadFromJsonAsync<DocumentTextDto>(JsonOptions, Ct))!.Stain.Should().Be("p120");

        await owner.PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = (string?)null }, Ct);
        (await StoredAsync(image)).Stain.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditStain_OnlyControlCharacters_400StainInvalidAndNothingChanged()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);

        var response = await scene.Clients[D1Role.Owner].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = "​‮\u0007" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Document.StainInvalid");
        (await StoredAsync(image)).Stain.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditStain_TooLong_400AndNothingChanged()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, image) = await PublishedWithImageAsync(scene);

        var response = await scene.Clients[D1Role.Owner].PutAsJsonAsync($"/api/cases/{caseId}/documents/{image}", new { stain = new string('s', CaseDocument.StainMaxLength + 1) }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Document.StainLength");
        (await StoredAsync(image)).Stain.Should().BeNull();
    }

    private async Task<(Guid Case, Guid Image)> PublishedWithImageAsync(D1Scene scene)
    {
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(@case.Id, 0, "photo.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        return (@case.Id, image.Id);
    }

    private Task<CaseDocument> StoredAsync(Guid documentId) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId, Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDocumentEditTests(SqliteApiFactory factory) : DocumentEditTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDocumentEditTests(PostgresApiFactory factory) : DocumentEditTests(factory), IClassFixture<PostgresApiFactory>;
