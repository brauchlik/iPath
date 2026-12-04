using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.ApiTokens;

// TOKEN2: a token acts as a subject account chosen by the admin who makes it. Who may be the subject, what the token can do (the subject's
// own rights narrowed by the scope, never more), and what ends it when the subject or the creator changes.
public abstract class ApiTokenSubjectTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string CaseScopes = "cases:read cases:write comments:write";

    private static readonly string[] CaseScopeList = CaseScopes.Split(' ');

    // Create for another account: both people are in the list, the audit entry names the subject and the creator is the actor, the creator is
    // mailed; the subject is no other system admin, can act, and exists. A use is audited as the subject.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_ForAnotherAccount_BothPeopleListed_AuditedAndMailed_RefusedForAdminsAndAccountsThatCannotAct()
    {
        var (admin, creator) = await _factory.SignedInClientAsync("tok2-create", Ct, Roles.Admin);
        var (_, member) = await _factory.SignedInClientAsync("tok2-member", Ct);
        var (_, otherAdmin) = await _factory.SignedInClientAsync("tok2-admin", Ct, Roles.Admin);
        var (_, locked) = await _factory.SignedInClientAsync("tok2-locked", Ct);
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);
        var (_, unconfirmed) = await _factory.SignedInClientAsync("tok2-unconf", Ct);
        await _factory.MakeUnableToActAsync(unconfirmed.Id, UnableToAct.Unconfirmed);

        var own = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.CasesRead]);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.CasesRead], actsAs: member.Id);

        var list = await admin.GetFromJsonAsync<JsonArray>("/api/admin/api-tokens", Ct);
        var row = list!.Single(t => t!["id"]!.GetValue<Guid>() == token.Id)!;
        row["actsAs"]!["id"]!.GetValue<Guid>().Should().Be(member.Id);
        row["createdBy"]!["id"]!.GetValue<Guid>().Should().Be(creator.Id);
        var ownRow = list!.Single(t => t!["id"]!.GetValue<Guid>() == own.Id)!;
        ownRow["actsAs"]!["id"]!.GetValue<Guid>().Should().Be(creator.Id, "the default is the creator itself");
        ownRow["createdBy"]!["id"]!.GetValue<Guid>().Should().Be(creator.Id);

        var created = (await _factory.ApiTokenAuditAsync(token.Id, "Created", 1, Ct)).Should().ContainSingle().Subject;
        created.UserId.Should().Be(creator.Id.ToString());
        created.Payload.Should().Contain(member.Id.ToString()).And.NotContain(token.Secret);
        var mails = await _factory.ReceivedMailsAsync(creator.Email, 2, Ct);
        mails.Should().Contain(m => m.Text.Contains(member.UserName));

        (await token.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var used = (await _factory.ApiTokenAuditAsync(token.Id, "Used", 1, Ct)).Should().ContainSingle().Subject;
        used.UserId.Should().Be(member.Id.ToString(), "the actor of a use is the subject");

        async Task<HttpResponseMessage> Create(Guid? subject) =>
            await admin.PostAsJsonAsync("/api/admin/api-tokens", new { name = $"Refused {Guid.NewGuid():N}", scopes = new[] { ApiScopes.CasesRead }, expiresInDays = 30, accountId = subject }, Ct);

        await AccountTests.AssertProblemAsync(await Create(otherAdmin.Id), HttpStatusCode.BadRequest, "ApiToken.SubjectIsAdmin");
        await AccountTests.AssertProblemAsync(await Create(locked.Id), HttpStatusCode.BadRequest, "ApiToken.SubjectCannotAct");
        await AccountTests.AssertProblemAsync(await Create(unconfirmed.Id), HttpStatusCode.BadRequest, "ApiToken.SubjectCannotAct");
        await AccountTests.AssertProblemAsync(await Create(Guid.NewGuid()), HttpStatusCode.BadRequest, "ApiToken.SubjectNotFound");
    }

    // The intersection: a token holds the subject's rights narrowed by its scopes. A plain member's token cannot change a foreign case, a
    // moderator's token can set its body site; a read-only token cannot write; each scope on one endpoint (cases:read, cases:write, comments:write);
    // and an API token never uses a moderator's power over somebody else's comment.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Token_ActsWithTheSubjectsRights_NarrowedByTheScope()
    {
        var (admin, _) = await _factory.SignedInClientAsync("tok2-ix", Ct, Roles.Admin);
        var (_, ownerAccount) = await _factory.SignedInClientAsync("tok2-owner", Ct);
        var (memberCookie, member) = await _factory.SignedInClientAsync("tok2-ix-member", Ct);
        var (moderatorCookie, moderator) = await _factory.SignedInClientAsync("tok2-ix-mod", Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "Token subjects");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var elsewhere = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Token elsewhere")).Id, GroupMembershipMode.Inherit, Ct);
        foreach (var account in new[] { ownerAccount, member, moderator })
        {
            await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        }

        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        var foreign = await _factory.CreateCaseAsync(group.Id, ownerAccount.Id, CaseState.Published, Ct);
        var hidden = await _factory.CreateCaseAsync(elsewhere.Id, ownerAccount.Id, CaseState.Published, Ct);
        var asMember = await _factory.CreateApiTokenAsync(admin, Ct, CaseScopeList, actsAs: member.Id);
        var asModerator = await _factory.CreateApiTokenAsync(admin, Ct, CaseScopeList, actsAs: moderator.Id);
        var readOnly = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.CasesRead], actsAs: moderator.Id);
        var body = new { version = foreign.Version, code = "C77.3" };

        // cases:read, as the subject: the case of the own group, never the case of a group the subject is not in.
        (await asMember.Client.GetAsync($"/api/cases/{foreign.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await asMember.Client.GetAsync($"/api/groups/{group.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await asMember.Client.GetAsync($"/api/groups/{elsewhere.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a group the subject is not in");
        (await memberCookie.GetAsync($"/api/cases/{hidden.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await asMember.Client.GetAsync($"/api/cases/{hidden.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "the answer of the subject's own cookie");

        // cases:write: a plain member's token answers as the member's cookie does for a foreign case; a moderator's token sets the body site.
        var byCookie = await memberCookie.PutAsJsonAsync($"/api/cases/{foreign.Id}/body-site", body, Ct);
        var byMemberToken = await asMember.Client.PutAsJsonAsync($"/api/cases/{foreign.Id}/body-site", body, Ct);
        byCookie.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        byMemberToken.StatusCode.Should().Be(byCookie.StatusCode);
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == foreign.Id, Ct))).BodySiteCode.Should().Be("C44.6");
        await AccountTests.AssertProblemAsync(await readOnly.Client.PutAsJsonAsync($"/api/cases/{foreign.Id}/body-site", body, Ct), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        var bySiteModerator = await asModerator.Client.PutAsJsonAsync($"/api/cases/{foreign.Id}/body-site", body, Ct);
        bySiteModerator.StatusCode.Should().Be(HttpStatusCode.OK, await bySiteModerator.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == foreign.Id, Ct))).BodySiteCode.Should().Be("C77.3");
        var changes = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Case" && e.ObjectId == foreign.Id.ToString()).ToListAsync(Ct));
        changes.Should().Contain(e => e.UserId == moderator.Id.ToString() && e.Payload.Contains(asModerator.Id.ToString()), "the change is the subject's, with the token in its entry");

        // cases:write, a new draft: owned by the subject.
        var started = await asMember.Client.PostAsJsonAsync($"/api/groups/{group.Id}/cases", new { title = "Started by a token" }, Ct);
        started.StatusCode.Should().Be(HttpStatusCode.Created, await started.Content.ReadAsStringAsync(Ct));
        var startedId = (await started.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!.GetValue<Guid>();
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == startedId, Ct))).OwnerId.Should().Be(member.Id);

        // comments:write: post, edit the own; the moderator's token cannot edit the member's comment, the moderator's cookie can.
        var posted = await asMember.Client.PostAsJsonAsync($"/api/cases/{foreign.Id}/comments", new { text = "Posted by a token." }, Ct);
        posted.StatusCode.Should().Be(HttpStatusCode.Created, await posted.Content.ReadAsStringAsync(Ct));
        var commentId = (await posted.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!.GetValue<Guid>();
        (await asMember.Client.PutAsJsonAsync($"/api/cases/{foreign.Id}/comments/{commentId}", new { text = "Edited by the token." }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var old = await _factory.AddCommentAsync(foreign.Id, member.Id, "An old opinion.", _factory.Time.GetUtcNow().AddDays(-3), Ct);
        (await asModerator.Client.PutAsJsonAsync($"/api/cases/{foreign.Id}/comments/{old.Id}", new { text = "Changed by a token." }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await asModerator.Client.DeleteAsync($"/api/cases/{foreign.Id}/comments/{old.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await moderatorCookie.PutAsJsonAsync($"/api/cases/{foreign.Id}/comments/{old.Id}", new { text = "Changed by the moderator." }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the moderator's own power is untouched");
    }

    // What ends a token: the subject locked or banned (the admin API), made a system admin, the creator losing the Admin role, or the creator locked or banned. Revoked in the same
    // save with the reason; unlocking or granting again does not bring it back.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("subject locked", "SubjectDisabled")]
    [InlineData("subject banned", "SubjectDisabled")]
    [InlineData("subject made admin", "SubjectNowAdmin")]
    [InlineData("creator demoted", "CreatorRoleRemoved")]
    [InlineData("creator locked", "CreatorDisabled")]
    [InlineData("creator banned", "CreatorDisabled")]
    public async Task Token_ForAnotherAccount_IsRevoked_WhenTheSubjectIsDisabledOrMadeAdminOrTheCreatorIsDemotedOrDisabled(string flow, string reason)
    {
        var (creatorClient, creator) = await _factory.SignedInClientAsync("tok2-end-creator", Ct, Roles.Admin);
        var (other, _) = await _factory.SignedInClientAsync("tok2-end-other", Ct, Roles.Admin);
        var (_, subject) = await _factory.SignedInClientAsync("tok2-end-subject", Ct);
        var token = await _factory.CreateApiTokenAsync(creatorClient, Ct, [ApiScopes.CasesRead], actsAs: subject.Id);
        (await token.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        switch (flow)
        {
            case "subject locked":
                (await other.PostAsync($"/api/admin/users/{subject.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "subject banned":
                (await other.PostAsJsonAsync($"/api/admin/users/{subject.Id}/ban", new { reason = "Test" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "subject made admin":
                (await other.PutAsync($"/api/admin/users/{subject.Id}/roles/Admin", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "creator locked":
                (await other.PostAsync($"/api/admin/users/{creator.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "creator banned":
                (await other.PostAsJsonAsync($"/api/admin/users/{creator.Id}/ban", new { reason = "Test" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            default:
                (await other.DeleteAsync($"/api/admin/users/{creator.Id}/roles/Admin", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
        }

        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
        var row = (await other.GetFromJsonAsync<JsonArray>("/api/admin/api-tokens?includeRevoked=true", Ct))!.Single(t => t!["id"]!.GetValue<Guid>() == token.Id)!;
        row["state"]!.GetValue<string>().Should().Be("Revoked");
        row["revokeReason"]!.GetValue<string>().Should().Be(reason);
        (await _factory.ApiTokenAuditAsync(token.Id, "Revoked", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain(reason);

        if (flow == "subject locked")
        {
            (await other.PostAsync($"/api/admin/users/{subject.Id}/unlock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
    }

    // The belt and braces: a role changed outside the handlers (the server's own command line) still stops the token at the next request.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("subject", "SubjectIsAdmin")]
    [InlineData("creator", "CreatorNotAdmin")]
    public async Task Token_ForAnotherAccount_IsRefused_WhenARoleChangesOutsideTheHandlers(string who, string reason)
    {
        var (creatorClient, creator) = await _factory.SignedInClientAsync("tok2-role-creator", Ct, Roles.Admin);
        var (_, subject) = await _factory.SignedInClientAsync("tok2-role-subject", Ct);
        var token = await _factory.CreateApiTokenAsync(creatorClient, Ct, [ApiScopes.CasesRead], actsAs: subject.Id);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await users.FindByIdAsync((who == "subject" ? subject.Id : creator.Id).ToString()) ?? throw new InvalidOperationException();
            (who == "subject" ? await users.AddToRoleAsync(user, Roles.Admin) : await users.RemoveFromRoleAsync(user, Roles.Admin)).Succeeded.Should().BeTrue();
            await scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>().SaveChangesAsync(Ct);
        }

        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
        (await _factory.ApiTokenAuditAsync(token.Id, "Refused", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain(reason);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteApiTokenSubjectTests(SqliteApiFactory factory) : ApiTokenSubjectTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresApiTokenSubjectTests(PostgresApiFactory factory) : ApiTokenSubjectTests(factory), IClassFixture<PostgresApiFactory>;
