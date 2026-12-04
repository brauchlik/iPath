using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// UI P3: the "Blind opinions" option can be set when a case is started and changed through the case edit (the version
// check applies) by whoever edits the case; switching it off shows every opinion at once.
public abstract class BlindOptionTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private const string Title = "Blind option case";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_BlindOpinionsSet_TheCaseIsBlind()
    {
        var scene = await D1Scene.OfAsync(_factory);

        var response = await scene.Clients[D1Role.Owner].PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "Blind start", blindOpinions = true }, Ct);
        var started = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await scene.DetailsAsync(D1Role.Owner, started.Id, Ct)).BlindOpinions.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_OptionOmitted_TheCaseIsNotBlind()
    {
        var scene = await D1Scene.OfAsync(_factory);

        var response = await scene.Clients[D1Role.Owner].PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "Open start" }, Ct);
        var started = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;

        (await scene.DetailsAsync(D1Role.Owner, started.Id, Ct)).BlindOpinions.Should().BeFalse();
    }

    // The editors (the sender, a moderator, a community admin, the system admin) may change it, and "can" says so; a
    // plain member may not (403); whoever does not see the case gets 404.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, HttpStatusCode.OK)]
    [InlineData(D1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.Member, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task EditCase_SwitchBlindOn_ByRole(D1Role role, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);

        var response = await EditAsync(scene, role, @case.Id, @case.Version, true);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var owner = await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct);
        owner.BlindOpinions.Should().Be(expected == HttpStatusCode.OK);
        var details = await DetailsOrNullAsync(scene, role, @case.Id);
        details?.Can.ChangeBlindOpinions.Should().Be(expected != HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_OptionOmitted_KeepsIt()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, null, title: "Renamed");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).BlindOpinions.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchBlindOff_ShowsEveryOpinionAtOnce()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);
        var posted = await scene.Clients[D1Role.Member].PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "An opinion." }, Ct);
        var opinion = (await posted.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{@case.Id}/comments/{opinion.Id}/lock", null, Ct);
        (await scene.DetailsAsync(D1Role.SecondMember, @case.Id, Ct)).Comments.Should().BeEmpty();

        var response = await EditAsync(scene, D1Role.Moderator, @case.Id, @case.Version, false);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var details = await scene.DetailsAsync(D1Role.SecondMember, @case.Id, Ct);
        details.BlindOpinions.Should().BeFalse();
        details.Comments.Should().ContainSingle(c => c.Id == opinion.Id);
        details.HiddenOpinionCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_StaleVersion_ConflictsAndChangesNothing()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version + 1, true);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.VersionConflict");
        (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).BlindOpinions.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchBlind_IsAuditedAsAChangedFieldWithoutValues()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);

        await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, true);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == @case.Id.ToString() && e.Action == "Edited")
            .ToListAsync(Ct));
        var payload = entries.Should().ContainSingle().Which.Payload;
        payload.Should().Contain("CommentsHiddenUntilOwnComment").And.Contain("\"BlindOpinions\":true");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchBlindOff_AuditRecordsTheNewValue()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);

        await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, false);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == @case.Id.ToString() && e.Action == "Edited")
            .ToListAsync(Ct));
        entries.Should().ContainSingle().Which.Payload.Should().Contain("\"BlindOpinions\":false");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_OrdinaryEdit_AuditHasNoBlindValue()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);

        await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, null, title: "Renamed");

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == @case.Id.ToString() && e.Action == "Edited")
            .ToListAsync(Ct));
        entries.Should().ContainSingle().Which.Payload.Should().NotContain("BlindOpinions");
    }

    // Hiding opinions after others have commented would hide what they have seen already: refused once any comment exists.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchBlindOn_CaseHasAComment_Conflicts()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);
        await _factory.AddCommentAsync(@case.Id, scene.Ids[D1Role.Member], "An open comment.", _factory.Time.GetUtcNow(), Ct);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, true);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.BlindOpinionsHaveComments");
        (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).BlindOpinions.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchBlindOff_CaseHasComments_IsAllowed()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);
        await _factory.AddCommentAsync(@case.Id, scene.Ids[D1Role.Member], "An old opinion.", _factory.Time.GetUtcNow().AddYears(-3), Ct);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, false);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_StaysBlind_CaseHasComments_IsAllowed()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);
        await _factory.AddCommentAsync(@case.Id, scene.Ids[D1Role.Member], "An old opinion.", _factory.Time.GetUtcNow().AddYears(-3), Ct);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, true, title: "Renamed");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SameValue_ChangesNothing()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await BlindCaseAsync(scene);

        var response = await EditAsync(scene, D1Role.Owner, @case.Id, @case.Version, true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var edits = await _factory.WithDbContextAsync(db => db.AuditLog
            .CountAsync(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == @case.Id.ToString() && e.Action == "Edited", Ct));
        edits.Should().Be(0);
    }

    private async Task<Case> BlindCaseAsync(D1Scene scene)
    {
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: Title);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        return @case;
    }

    private static Task<HttpResponseMessage> EditAsync(D1Scene scene, D1Role role, Guid caseId, int version, bool? blind, string title = Title) =>
        scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}", new { version, title, accessionNo = "T-1", caseType = "Histology", blindOpinions = blind }, Ct);

    private static async Task<CaseDto?> DetailsOrNullAsync(D1Scene scene, D1Role role, Guid caseId)
    {
        var response = await scene.Clients[role].GetAsync($"/api/cases/{caseId}", Ct);
        return response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<CaseDto>(JsonOptions, Ct) : null;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteBlindOptionTests(SqliteApiFactory factory) : BlindOptionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresBlindOptionTests(PostgresApiFactory factory) : BlindOptionTests(factory), IClassFixture<PostgresApiFactory>;
