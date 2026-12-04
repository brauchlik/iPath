using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Admin;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Infrastructure.Accounts;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// D1, drafts: the sender's only, on every read path; a draft untouched for Drafts:TrashAfter moves to the trash in the
// daily sweep and then nobody sees it; a system admin lists the trash (ids, dates, image count) and purges entries.
// The tests age a draft by setting its last change back (advancing the shared clock by a month would expire the
// scene's sessions).
public abstract class DraftTrashTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan TrashAfter => DraftTrashSettings.DefaultTrashAfter;

    // Drafts are the sender's only, on every read path, before the trash too.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(D1Scene.Roles), MemberType = typeof(D1Scene))]
    public async Task Draft_EveryReadPath_OnlyTheSender(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var (draft, image) = await DraftWithImageAsync(scene, group);
        var client = scene.Clients[role];
        var sees = role == D1Role.Owner;

        var hidden = (await client.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;
        var details = await client.GetAsync($"/api/cases/{draft}", Ct);
        var original = await client.GetAsync($"/api/images/{image}", Ct);
        var thumbnail = await client.GetAsync($"/api/images/{image}/thumbnails/small", Ct);

        hidden.Any(c => c.Id == draft).Should().Be(sees);
        details.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        original.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        thumbnail.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sweep_DraftUntouchedLongEnough_MovesToTrashAndTheSenderNoLongerSeesIt()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var (draft, image) = await DraftWithImageAsync(scene, group);
        var (recent, _) = await DraftWithImageAsync(scene, group);
        var now = _factory.Time.GetUtcNow();
        await AgeAsync(draft, now - TrashAfter - TimeSpan.FromMinutes(1));
        await AgeAsync(recent, now - TrashAfter + TimeSpan.FromMinutes(1));

        await SweepAsync();

        var owner = scene.Clients[D1Role.Owner];
        var hidden = (await owner.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;
        hidden.Select(c => c.Id).Should().Contain(recent).And.NotContain(draft);
        (await owner.GetAsync($"/api/cases/{draft}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/images/{image}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/images/{image}/thumbnails/small", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PutAsJsonAsync($"/api/cases/{draft}", new { version = 1, title = "Revived" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"/api/cases/{draft}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var stored = await StoredAsync(draft);
        (stored.State, stored.TrashedOn).Should().Be((CaseState.Draft, now));
        (await CaseAuditAsync(draft)).Should().ContainSingle(e => e.Action == "MovedToTrash")
            .Which.Should().BeEquivalentTo(new { UserId = "system", Payload = $"{{\"GroupId\":\"{group}\",\"OwnerId\":\"{scene.Ids[D1Role.Owner]}\",\"ImageCount\":1}}" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sweep_PublishedOrUnpublishedCase_NeverTrashed()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var published = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var unpublished = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Unpublished, Ct);
        var old = _factory.Time.GetUtcNow() - TrashAfter - TimeSpan.FromDays(400);
        await AgeAsync(published.Id, old);
        await AgeAsync(unpublished.Id, old);

        await SweepAsync();

        (await StoredAsync(published.Id)).TrashedOn.Should().BeNull();
        (await StoredAsync(unpublished.Id)).TrashedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ListTrash_SystemAdmin_IdsDatesAndImageCountOnly()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (draft, _) = await DraftWithImageAsync(scene, scene.Group, "Secret title");
        await AgeAsync(draft, _factory.Time.GetUtcNow() - TrashAfter - TimeSpan.FromDays(1));
        await SweepAsync();

        var response = await scene.Clients[D1Role.SystemAdmin].GetAsync("/api/admin/trash", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync(Ct);
        text.Should().NotContain("Secret title");
        var items = (await response.Content.ReadFromJsonAsync<List<TrashedDraftDto>>(JsonOptions, Ct))!;
        items.Should().ContainSingle(i => i.CaseId == draft).Which.Should().BeEquivalentTo(new
        {
            GroupId = scene.Group,
            OwnerId = scene.Ids[D1Role.Owner],
            TrashedOn = _factory.Time.GetUtcNow(),
            ImageCount = 1,
        });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    public async Task Trash_NotASystemAdmin_403(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (draft, _) = await DraftWithImageAsync(scene, scene.Group);
        await AgeAsync(draft, _factory.Time.GetUtcNow() - TrashAfter - TimeSpan.FromDays(1));
        await SweepAsync();

        (await scene.Clients[role].GetAsync("/api/admin/trash", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await scene.Clients[role].DeleteAsync($"/api/admin/trash/{draft}", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredAsync(draft)).Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PurgeTrash_SystemAdmin_DeletesCaseDocumentsAndFilesAudited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (draft, image) = await DraftWithImageAsync(scene, scene.Group);
        var blob = Path.Combine(_factory.FilesRoot, "blobs", CaseImage.BlobKeyFor(draft, image).Replace('/', Path.DirectorySeparatorChar));
        File.Exists(blob).Should().BeTrue();
        await AgeAsync(draft, _factory.Time.GetUtcNow() - TrashAfter - TimeSpan.FromDays(1));
        await SweepAsync();

        var response = await scene.Clients[D1Role.SystemAdmin].DeleteAsync($"/api/admin/trash/{draft}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.Id == draft, Ct))).Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.CaseId == draft, Ct))).Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.CaseImages.AnyAsync(i => i.CaseId == draft, Ct))).Should().BeFalse();
        File.Exists(blob).Should().BeFalse();
        (await CaseAuditAsync(draft)).Should().ContainSingle(e => e.Action == "Purged")
            .Which.UserId.Should().Be(scene.Ids[D1Role.SystemAdmin].ToString());
    }

    // Purge deletes only what is in the trash: a live draft or case is 404, so it can never delete one.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Draft)]
    [InlineData(CaseState.Published)]
    public async Task PurgeTrash_NotInTheTrash_404AndKept(CaseState state)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], state, Ct);

        var response = await scene.Clients[D1Role.SystemAdmin].DeleteAsync($"/api/admin/trash/{@case.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotTrashed.Code);
        (await StoredAsync(@case.Id)).Should().NotBeNull();
    }

    // The sweep reads the draft and writes it under its version: an edit in between makes the sweep's save conflict, and
    // the draft (no longer untouched) stays out of the trash.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sweep_EditMeanwhile_DraftStaysWithTheSender()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (draft, _) = await DraftWithImageAsync(scene, scene.Group);
        await AgeAsync(draft, _factory.Time.GetUtcNow() - TrashAfter - TimeSpan.FromDays(1));
        var version = (await StoredAsync(draft)).Version;
        var edited = await scene.Clients[D1Role.Owner].PutAsJsonAsync($"/api/cases/{draft}", new { version, title = "Touched" }, Ct);
        edited.StatusCode.Should().Be(HttpStatusCode.OK);

        await SweepAsync();

        (await StoredAsync(draft)).TrashedOn.Should().BeNull();
    }

    private async Task<(Guid Draft, Guid Image)> DraftWithImageAsync(D1Scene scene, Guid group, string title = "Draft")
    {
        var owner = scene.Clients[D1Role.Owner];
        var created = await owner.PostAsJsonAsync($"/api/groups/{group}/cases", new { title }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var draft = (await created.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Id;
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "draft.png");
        var uploaded = await owner.PostAsync($"/api/cases/{draft}/images", form, Ct);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Ct));
        return (draft, (await uploaded.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!.Id);
    }

    // Past the audit stamping on purpose: only the test may write a last change in the past.
    private Task AgeAsync(Guid caseId, DateTimeOffset modifiedOn) =>
        _factory.WithDbContextAsync(db => db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ModifiedOn, modifiedOn), Ct));

    private async Task SweepAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sweep = scope.ServiceProvider.GetServices<IDailyCleanup>().Single(c => c.Name == "DraftTrash");
        await sweep.RunAsync(scope.ServiceProvider, Ct);
    }

    private Task<Case> StoredAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, Ct));

    private Task<List<Domain.Audit.AuditLogEntry>> CaseAuditAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == caseId.ToString())
            .ToListAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDraftTrashTests(SqliteApiFactory factory) : DraftTrashTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDraftTrashTests(PostgresApiFactory factory) : DraftTrashTests(factory), IClassFixture<PostgresApiFactory>;
