using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Memberships;

// "Add" autocomplete of the membership grid. "Search all users" is the widest read of accounts a moderator gets, so it has the
// strictest tests: who may call it, the minimum length, the limit, prefix matching on user name and full name only, never an
// email, only accounts that can act, banned users shown as banned, and the rate limit.
public abstract class MemberSearchTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record Scene(Community Community, Group Group, Person SysAdmin, Person CommunityAdmin, Person Moderator, Person Member, Person Outsider, Person OtherModerator, string Tag);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCandidates_AccessByCaller()
    {
        var s = await SceneAsync();
        var url = $"/api/groups/{s.Group.Id}/member-candidates";
        var body = new { text = s.Tag, allUsers = true };

        (await s.SysAdmin.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.CommunityAdmin.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.Moderator.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "all users is for the admins");
        (await s.Moderator.Client.PostAsJsonAsync(url, new { text = s.Tag }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "a moderator adds people of the community");
        (await s.Member.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.Outsider.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.OtherModerator.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var anonymous = _factory.CreateBrowser();
        (await anonymous.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityCandidates_AccessByCaller()
    {
        var s = await SceneAsync();
        var url = $"/api/communities/{s.Community.Id}/member-candidates";
        var body = new { text = s.Tag };

        (await s.SysAdmin.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.CommunityAdmin.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.Moderator.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a moderator is not a community admin");
        (await s.Member.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.Outsider.Client.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var anonymous = _factory.CreateBrowser();
        (await anonymous.PostAsJsonAsync(url, body, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("ab")]
    [InlineData(" a  ")]
    public async Task Candidates_TextShorterThanThreeCharacters_400(string text)
    {
        var s = await SceneAsync();

        var group = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text, allUsers = true }, Ct);
        var community = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/communities/{s.Community.Id}/member-candidates", new { text }, Ct);

        group.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await group.ProblemCodeAsync(Ct)).Should().Be("Search.TextLength");
        community.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_TextLongerThanTheMaximum_400()
    {
        var s = await SceneAsync();

        var response = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text = new string('a', 101), allUsers = true }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_AtMostTen_OrderedByUserName()
    {
        var s = await SceneAsync();
        for (var i = 0; i < 12; i++)
        {
            await _factory.CreateAccountAsync("lim", Ct, userName: $"{s.Tag}-many-{i:00}");
        }

        var response = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text = $"{s.Tag}-many", allUsers = true }, Ct);

        var names = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().Select(c => c.GetProperty("userName").GetString()!).ToList();
        names.Should().HaveCount(10);
        names.Should().BeInAscendingOrder(StringComparer.OrdinalIgnoreCase);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_PrefixOfUserNameOrFullName_NotContains_NeverTheEmail_NoEmailInTheAnswer()
    {
        var s = await SceneAsync();
        var byName = await _factory.CreateAccountAsync("pre", Ct, userName: $"{s.Tag}-anna");
        var inside = await _factory.CreateAccountAsync("pre", Ct, userName: $"x{s.Tag}-anna");
        var byEmail = await _factory.CreateAccountAsync($"{s.Tag}mailonly", Ct, userName: $"unrelated-{s.Tag}");
        await _factory.SaveAsync(
            db =>
            {
                var profile = db.UserProfiles.Single(p => p.Id == byName.Id);
                profile.Update(profile.ToValues() with { FirstName = "Zelda", FamilyName = $"Fam{s.Tag}", Organisation = "Secret Hospital" });
            },
            Ct);

        var prefix = await Candidates(s, $"{s.Tag}-ann");
        var fullName = await Candidates(s, "zelda fam");
        var email = await Candidates(s, $"{s.Tag}mailonly");
        var family = await Candidates(s, $"fam{s.Tag}");

        prefix.Should().Contain(byName.Id.ToString().ToLowerInvariant()).And.NotContain(inside.Id.ToString().ToLowerInvariant());
        fullName.Should().Contain(byName.Id.ToString().ToLowerInvariant(), "the full name 'First Family' is matched as a prefix");
        email.Should().NotContain(byEmail.Id.ToString().ToLowerInvariant(), "the email is never matched");
        family.Should().Contain(byName.Id.ToString().ToLowerInvariant());
        foreach (var answer in new[] { prefix, fullName, family })
        {
            answer.Should().NotContain("@").And.NotContain("mail");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_OnlyAccountsThatCanAct()
    {
        var s = await SceneAsync();
        var fine = await _factory.CreateAccountAsync("act", Ct, userName: $"{s.Tag}-fine");
        var banned = await _factory.CreateAccountAsync("act", Ct, userName: $"{s.Tag}-banned");
        var disabled = await _factory.CreateAccountAsync("act", Ct, userName: $"{s.Tag}-disabled");
        var unconfirmed = await _factory.CreateAccountAsync("act", Ct, confirmed: false, userName: $"{s.Tag}-unconfirmed");
        await _factory.SetStatusAsync(banned.Id, AccountStatus.Banned, Ct);
        await _factory.SetStatusAsync(disabled.Id, AccountStatus.Disabled, Ct);

        var found = await Candidates(s, $"{s.Tag}-");

        found.Should().Contain(fine.Id.ToString().ToLowerInvariant());
        found.Should().NotContain(banned.Id.ToString().ToLowerInvariant()).And.NotContain(disabled.Id.ToString().ToLowerInvariant()).And.NotContain(unconfirmed.Id.ToString().ToLowerInvariant());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_BannedHereAreShownAsBanned_ListedOnesAsListed()
    {
        var s = await SceneAsync();
        var banned = await _factory.CreateAccountAsync("sh", Ct, userName: $"{s.Tag}-bannedhere");
        var listed = await _factory.CreateAccountAsync("sh", Ct, userName: $"{s.Tag}-listed");
        var communityBanned = await _factory.CreateAccountAsync("sh", Ct, userName: $"{s.Tag}-cbanned");
        await _factory.BanGroupMemberAsync(s.Group.Id, banned.Id, "Spam", Ct);
        await _factory.AddGroupMemberAsync(s.Group.Id, listed.Id, Ct);
        await _factory.SaveAsync(db => db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), s.Community.Id, communityBanned.Id, CommunityRole.Banned, "x", _factory.Time.GetUtcNow()).Value), Ct);

        var group = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text = $"{s.Tag}-", allUsers = true }, Ct);
        var community = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/communities/{s.Community.Id}/member-candidates", new { text = $"{s.Tag}-" }, Ct);

        var inGroup = (await group.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToDictionary(c => c.GetProperty("userName").GetString()!);
        var inCommunity = (await community.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToDictionary(c => c.GetProperty("userName").GetString()!);
        inGroup[$"{s.Tag}-bannedhere"].GetProperty("banned").GetBoolean().Should().BeTrue();
        inGroup[$"{s.Tag}-listed"].GetProperty("listed").GetBoolean().Should().BeTrue();
        inGroup[$"{s.Tag}-listed"].GetProperty("banned").GetBoolean().Should().BeFalse();
        inCommunity[$"{s.Tag}-cbanned"].GetProperty("banned").GetBoolean().Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCandidates_ByDefaultOnlyTheCommunitysMembers_AllUsersOnRequest()
    {
        var s = await SceneAsync();
        var inCommunity = await _factory.CreateAccountAsync("dc", Ct, userName: $"{s.Tag}-incommunity");
        var outside = await _factory.CreateAccountAsync("dc", Ct, userName: $"{s.Tag}-outside");
        await _factory.AddMembershipAsync(s.Community.Id, inCommunity.Id, CommunityRole.Member, Ct);

        var narrow = await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text = $"{s.Tag}-" }, Ct);
        var wide = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text = $"{s.Tag}-", allUsers = true }, Ct);

        var narrowBody = await narrow.Content.ReadAsStringAsync(Ct);
        var wideBody = await wide.Content.ReadAsStringAsync(Ct);
        narrowBody.Should().Contain(inCommunity.Id.ToString().ToLowerInvariant()).And.NotContain(outside.Id.ToString().ToLowerInvariant());
        wideBody.Should().Contain(outside.Id.ToString().ToLowerInvariant());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_UnknownGroupOrCommunity_ForbiddenForTheCallerWithoutTheRight_NotFoundOnlyWithIt()
    {
        var s = await SceneAsync();

        (await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{Guid.CreateVersion7()}/member-candidates", new { text = "abcd" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.SysAdmin.Client.PostAsJsonAsync($"/api/groups/{Guid.CreateVersion7()}/member-candidates", new { text = "abcd" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.Moderator.Client.PostAsJsonAsync($"/api/communities/{Guid.CreateVersion7()}/member-candidates", new { text = "abcd" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // X8 (H1 rule A): the choices of the user views are the system admin's alone; they show a ban.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Choices_SystemAdminOnly_AndShowBans()
    {
        var s = await SceneAsync();
        var other = await _factory.CreateGroupAsync(s.Community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("ch", Ct);
        await _factory.BanGroupMemberAsync(s.Group.Id, target.Id, "x", Ct);

        var banned = await s.SysAdmin.Client.PostAsJsonAsync($"/api/admin/users/{target.Id}/group-choices", new { text = s.Group.Name }, Ct);
        var free = await s.SysAdmin.Client.PostAsJsonAsync($"/api/admin/users/{target.Id}/group-choices", new { text = other.Name }, Ct);
        var communities = await s.SysAdmin.Client.PostAsJsonAsync($"/api/admin/users/{target.Id}/community-choices", new { text = s.Community.Name }, Ct);

        (await banned.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().Should().ContainSingle().Which.GetProperty("banned").GetBoolean().Should().BeTrue();
        (await free.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().Should().ContainSingle().Which.GetProperty("banned").GetBoolean().Should().BeFalse();
        (await communities.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetArrayLength().Should().Be(1);
        foreach (var caller in new[] { s.Moderator, s.CommunityAdmin, s.Member })
        {
            (await caller.Client.PostAsJsonAsync($"/api/admin/users/{target.Id}/group-choices", new { text = "group" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await caller.Client.PostAsJsonAsync($"/api/admin/users/{target.Id}/community-choices", new { text = "member search" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    // R1b: the add-by-name route (POST /api/groups/{id}/members with a query) is retired; a person is found by the candidate search and
    // saved by id. A moderator finds the people of the group's community by user name or full name, never by email; nobody finds an
    // account by email (the old exact-email add for the admins is not carried over).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("moderator", "userName", true)]
    [InlineData("moderator", "fullName", true)]
    [InlineData("moderator", "email", false)]
    [InlineData("admin", "userName", true)]
    [InlineData("admin", "email", false)]
    public async Task GroupCandidates_ByUserNameFullNameOrEmail_FindsTheCommunityMember_NeverByEmail(string caller, string by, bool found)
    {
        var s = await SceneAsync();
        var candidate = await _factory.CreateAccountAsync("cand", Ct, userName: $"{s.Tag}-cand");
        await _factory.AddMembershipAsync(s.Community.Id, candidate.Id, CommunityRole.Member, Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == candidate.Id).Update(new ProfileValues("Pia", $"Panel{s.Tag}", null, null, null, null, null, null, null, null)), Ct);
        var text = by switch
        {
            "userName" => $"{s.Tag}-cand",
            "email" => candidate.Email.ToUpperInvariant(),
            _ => $"pia panel{s.Tag}",
        };

        var response = await (caller == "admin" ? s.CommunityAdmin : s.Moderator).Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text, allUsers = caller == "admin" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Contains(candidate.Id.ToString(), StringComparison.OrdinalIgnoreCase).Should().Be(found);
        body.Should().NotContain("@");
    }

    // One answer for a name nobody has, an account outside the community, and one that cannot act: an empty list, the text not
    // echoed, nothing audited (the old route answered 404 Member.NotFoundOrCannotBeAdded and audited the refused lookup).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unknown")]
    [InlineData("outsider")]
    [InlineData("banned")]
    [InlineData("disabled")]
    [InlineData("unconfirmed")]
    [InlineData("locked")]
    public async Task GroupCandidates_ModeratorSearchForNobodyOrSomeoneNotAddable_SameEmptyAnswer_NothingAuditedOrEchoed(string case_)
    {
        var s = await SceneAsync();
        var text = $"{s.Tag}-{case_}";
        if (case_ != "unknown")
        {
            var account = await _factory.CreateAccountAsync("na", Ct, userName: text);
            if (case_ != "outsider")
            {
                await _factory.AddMembershipAsync(s.Community.Id, account.Id, CommunityRole.Member, Ct);
                await _factory.MakeUnableToActAsync(account.Id, Enum.Parse<UnableToAct>(case_, ignoreCase: true));
            }
        }

        var auditBefore = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));
        var response = await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().Be("[]");
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(auditBefore);
    }

    private async Task<string> Candidates(Scene s, string text)
    {
        var response = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Group.Id}/member-candidates", new { text, allUsers = true }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadAsStringAsync(Ct)).ToLowerInvariant();
    }

    private async Task<Scene> SceneAsync()
    {
        var tag = $"zq{Guid.NewGuid():N}"[..12];
        var community = await _factory.CreateCommunityAsync(Ct, "Member search community");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var otherGroup = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        async Task<Person> PersonAsync(string prefix, params string[] roles)
        {
            var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles);
            return new Person(client, account.Id);
        }

        var sysAdmin = await PersonAsync("ms-sys", Application.Accounts.Roles.Admin);
        var communityAdmin = await PersonAsync("ms-cadmin");
        var moderator = await PersonAsync("ms-mod");
        var member = await PersonAsync("ms-member");
        var outsider = await PersonAsync("ms-outsider");
        var otherModerator = await PersonAsync("ms-othermod");
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        await _factory.AddGroupMemberAsync(group.Id, moderator.Id, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, member.Id, Ct);
        await _factory.AssignModeratorAsync(otherGroup.Id, otherModerator.Id, Ct);
        return new Scene(community, group, sysAdmin, communityAdmin, moderator, member, outsider, otherModerator, tag);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteMemberSearchTests(SqliteApiFactory factory) : MemberSearchTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresMemberSearchTests(PostgresApiFactory factory) : MemberSearchTests(factory), IClassFixture<PostgresApiFactory>;

// The search endpoints are limited per signed-in caller; a host of its own with small limits.
public sealed class MemberSearchRateLimitTests(MemberSearchRateLimitTests.LimitedApiFactory factory) : IClassFixture<MemberSearchRateLimitTests.LimitedApiFactory>
{
    private const int Permits = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CandidateSearch_MoreThanTheLimitByOneCaller_429ForThatCallerOnly()
    {
        factory.SkipIfUnavailable();
        var community = await factory.CreateCommunityAsync(Ct, "Search limit");
        var first = await CommunityAdminAsync(community.Id, "slfirst");
        var second = await CommunityAdminAsync(community.Id, "slsecond");

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await first.PostAsJsonAsync($"/api/communities/{community.Id}/member-candidates", new { text = "probe" }, Ct)).StatusCode);
        }

        var other = await second.PostAsJsonAsync($"/api/communities/{community.Id}/member-candidates", new { text = "probe" }, Ct);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.OK, Permits), HttpStatusCode.TooManyRequests]);
        other.StatusCode.Should().Be(HttpStatusCode.OK, "another caller has a budget of its own");
    }

    // R1b: the group candidate search is what remains of the by-name add (the route and its own MemberLookup limit are retired): it has
    // the same per-caller limit.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCandidateSearch_MoreThanTheLimitByOneCaller_429ForThatCallerOnly()
    {
        factory.SkipIfUnavailable();
        var community = await factory.CreateCommunityAsync(Ct, "Group search limit");
        var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var first = await CommunityAdminAsync(community.Id, "glfirst");
        var second = await CommunityAdminAsync(community.Id, "glsecond");

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await first.PostAsJsonAsync($"/api/groups/{group.Id}/member-candidates", new { text = "probe" }, Ct)).StatusCode);
        }

        var other = await second.PostAsJsonAsync($"/api/groups/{group.Id}/member-candidates", new { text = "probe" }, Ct);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.OK, Permits), HttpStatusCode.TooManyRequests]);
        other.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<HttpClient> CommunityAdminAsync(Guid communityId, string prefix)
    {
        var (client, account) = await factory.SignedInClientAsync(prefix, Ct);
        await factory.AddMembershipAsync(communityId, account.Id, CommunityRole.Admin, Ct);
        return client;
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) => MemberSearchPermits = Permits;
    }
}
