using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Memberships;

// NAMES1, driven from the rule table in the NAMES1 report (project archive): a user name that looks like an address (imported legacy
// accounts) never leaves the server to a reader who is not an admin in an admin grid (N3 to N5); the admin grids keep the raw name
// (N1, N2). The raw response bodies are read, not only the parsed fields.
public abstract class NameVisibilityTests(ApiFactory factory)
{
    private const string Domain = "@names1.localhost";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id, string UserName);

    private sealed record Scene(
        Community Community,
        Group Own,
        Person SysAdmin,
        Person CommunityAdmin,
        Person Moderator,
        Person Member,
        Person Developer,
        Person ModeratorWithoutName,
        Person ModeratorWithFullName,
        Person ListedWithoutName,
        Person ListedWithFullName);

    // X6: the moderators and the members that a group page names, read by an ordinary member and by a moderator.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupPage_AddressShapedModeratorsAndMembers_NeverInTheBody_ForMemberAndModerator()
    {
        var s = await SceneAsync();

        foreach (var reader in new[] { s.Member, s.Moderator })
        {
            var body = await reader.Client.GetStringAsync($"/api/groups/{s.Own.Id}", Ct);

            AssertNoAddress(body, s);
            var moderators = JsonDocument.Parse(body).RootElement.GetProperty("moderators").EnumerateArray().ToList();
            Named(moderators, s.ModeratorWithFullName).Should().Be("Ada Lovelace");
            Named(moderators, s.ModeratorWithoutName).Should().BeNull("no full name: the UI says iPath user");
        }

        var asModerator = JsonDocument.Parse(await s.Moderator.Client.GetStringAsync($"/api/groups/{s.Own.Id}", Ct)).RootElement.GetProperty("members");
        Named(asModerator.EnumerateArray().ToList(), s.ListedWithFullName).Should().Be("Ada Lovelace");
        Named(asModerator.EnumerateArray().ToList(), s.ListedWithoutName).Should().BeNull();
    }

    // N3: the group's moderators manage members through the grid; they identify accounts by the safe name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupMemberGrid_AsModerator_NeverCarriesAnAddressShapedName()
    {
        var s = await SceneAsync();

        var rows = await (await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-rows/search", new { pageSize = 100 }, Ct)).Content.ReadAsStringAsync(Ct);
        var candidates = await (await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-candidates", new { text = "leg" }, Ct)).Content.ReadAsStringAsync(Ct);

        AssertNoAddress(rows, s);
        AssertNoAddress(candidates, s);
        JsonDocument.Parse(rows).RootElement.GetProperty("items").EnumerateArray().Should().Contain(r => r.GetProperty("userId").GetGuid() == s.ListedWithFullName.Id);
    }

    // R1b: the single add route (whose answer carried the new member) is retired; after a moderator's Save the list carries no
    // address-shaped name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveRow_AsModerator_TheNewMemberInTheListsCarriesNoAddressShapedName()
    {
        var s = await SceneAsync();
        var newcomer = await LegacyAsync("leg-new", null, null);
        await _factory.AddMembershipAsync(s.Community.Id, newcomer.Id, CommunityRole.Member, Ct);

        var response = await _factory.SaveGroupRowAsync(s.Moderator.Client, s.Own.Id, newcomer.Id, "Member", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
        var rows = await (await s.Moderator.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-rows/search", new { pageSize = 100 }, Ct)).Content.ReadAsStringAsync(Ct);
        JsonDocument.Parse(rows).RootElement.GetProperty("items").EnumerateArray().Should().Contain(r => r.GetProperty("userId").GetGuid() == newcomer.Id);
        rows.Should().NotContain(newcomer.UserName).And.NotContain(Domain);
    }

    // The feedback list: a developer who is not a system admin gets the safe name; the system admin the raw one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FeedbackList_DeveloperSeesTheSafeName_SystemAdminTheRawOne()
    {
        var s = await SceneAsync();
        var text = $"names1-{Guid.NewGuid():N}";
        (await s.ListedWithoutName.Client.PostAsJsonAsync("/api/feedback", new { text }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var asDeveloper = await (await s.Developer.Client.PostAsJsonAsync("/api/admin/feedback/search", new { text }, Ct)).Content.ReadAsStringAsync(Ct);
        var asAdmin = await (await s.SysAdmin.Client.PostAsJsonAsync("/api/admin/feedback/search", new { text }, Ct)).Content.ReadAsStringAsync(Ct);

        asDeveloper.Should().Contain(text).And.NotContain(Domain);
        asAdmin.Should().Contain(s.ListedWithoutName.UserName);
    }

    // The feedback search of a developer does not match an address-shaped user name; the system admin's does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FeedbackSearch_AddressShapedUserName_OnlyTheSystemAdminMatchesIt_AndTheFullNameIsShown()
    {
        var s = await SceneAsync();
        var text = $"names1-{Guid.NewGuid():N}";
        (await s.ListedWithFullName.Client.PostAsJsonAsync("/api/feedback", new { text }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var address = s.ListedWithFullName.UserName;

        foreach (var needle in new[] { address, address[..12], "names1.localhost" })
        {
            (await FeedbackFromAsync(s.Developer, needle)).Should().BeEmpty($"a developer searching '{needle}'");
            (await FeedbackFromAsync(s.SysAdmin, needle)).Where(i => i.Text == text).Should().ContainSingle($"the system admin searching '{needle}'").Which.From.Should().Be(address);
        }

        (await FeedbackFromAsync(s.Developer, text)).Should().ContainSingle().Which.From.Should().Be("Ada Lovelace");
    }

    // The class shares one database, so other tests' feedback from address-shaped senders matches the same needles: a test finds its own
    // item by its unique text.
    private async Task<List<(string Text, string? From)>> FeedbackFromAsync(Person who, string text)
    {
        var body = await (await who.Client.PostAsJsonAsync("/api/admin/feedback/search", new { text }, Ct)).Content.ReadAsStringAsync(Ct);
        return JsonDocument.Parse(body).RootElement.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("text").GetString()!, i.GetProperty("from").GetString())).ToList();
    }

    // N1 and N2: the admin grids are unchanged, the raw user name stays (pinned).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AdminGrids_KeepTheRawUserName()
    {
        var s = await SceneAsync();
        var raw = s.ListedWithoutName.UserName;
        var rawWithName = s.ListedWithFullName.UserName;

        foreach (var admin in new[] { s.SysAdmin, s.CommunityAdmin })
        {
            var rows = await (await admin.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-rows/search", new { pageSize = 100 }, Ct)).Content.ReadAsStringAsync(Ct);
            rows.Should().Contain(raw).And.Contain(rawWithName);
            var candidates = await (await admin.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-candidates", new { text = "leg", allUsers = true }, Ct)).Content.ReadAsStringAsync(Ct);
            if (admin == s.SysAdmin)
            {
                candidates.Should().Contain(raw);
            }

            var members = await (await admin.Client.PostAsJsonAsync($"/api/communities/{s.Community.Id}/member-rows/search", new { pageSize = 100 }, Ct)).Content.ReadAsStringAsync(Ct);
            members.Should().Contain(raw);
            (await admin.Client.GetStringAsync($"/api/communities/{s.Community.Id}/members", Ct)).Should().Contain(raw);
        }

        var users = await (await s.SysAdmin.Client.PostAsJsonAsync("/api/admin/users/search", new { text = "leg" }, Ct)).Content.ReadAsStringAsync(Ct);
        users.Should().Contain(raw);
    }

    // N8: only a system admin matches an address-shaped user name; a moderator and a community admin find such a person by the full name only.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("moderator", false)]
    [InlineData("communityAdmin", false)]
    [InlineData("sysAdmin", true)]
    public async Task Search_AddressShapedUserName_OnlyTheSystemAdminMatchesIt_TheFullNameAlwaysDoes(string who, bool matchesAddress)
    {
        var s = await SceneAsync();
        var searcher = who switch { "moderator" => s.Moderator, "communityAdmin" => s.CommunityAdmin, _ => s.SysAdmin };
        var target = s.ListedWithFullName;
        var needles = new[] { target.UserName, target.UserName[..12], "names1.localhost" };

        foreach (var needle in needles)
        {
            (await GroupRowsAsync(searcher, s, needle)).Should().Be(matchesAddress, $"group member-rows search for '{needle}'");
            if (needle != needles[^1])
            {
                (await GroupCandidatesAsync(searcher, s, needle)).Should().Be(matchesAddress, $"group candidates for '{needle}'");
            }

            if (who != "moderator")
            {
                (await CommunityRowsAsync(searcher, s, needle)).Should().Be(matchesAddress, $"community member-rows search for '{needle}'");
                if (needle != needles[^1])
                {
                    (await CommunityCandidatesAsync(searcher, s, needle)).Should().Be(matchesAddress, $"community candidates for '{needle}'");
                }
            }
        }

        (await GroupRowsAsync(searcher, s, "Lovelace")).Should().BeTrue("the full name still finds the person");
        (await GroupCandidatesAsync(searcher, s, "Ada Lov")).Should().BeTrue();
        if (who != "moderator")
        {
            (await CommunityRowsAsync(searcher, s, "Lovelace")).Should().BeTrue();
            (await CommunityCandidatesAsync(searcher, s, "Ada Lov")).Should().BeTrue();
        }
    }

    private async Task<bool> GroupRowsAsync(Person who, Scene s, string text) =>
        await HasAsync(await who.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-rows/search", new { search = text, pageSize = 100 }, Ct), "items", s.ListedWithFullName);

    private async Task<bool> CommunityRowsAsync(Person who, Scene s, string text) =>
        await HasAsync(await who.Client.PostAsJsonAsync($"/api/communities/{s.Community.Id}/member-rows/search", new { search = text, pageSize = 100 }, Ct), "items", s.ListedWithFullName);

    private async Task<bool> GroupCandidatesAsync(Person who, Scene s, string text) =>
        await HasAsync(await who.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-candidates", new { text, allUsers = who.Id != s.Moderator.Id }, Ct), null, s.ListedWithFullName);

    private async Task<bool> CommunityCandidatesAsync(Person who, Scene s, string text) =>
        await HasAsync(await who.Client.PostAsJsonAsync($"/api/communities/{s.Community.Id}/member-candidates", new { text }, Ct), null, s.ListedWithFullName);

    private static async Task<bool> HasAsync(HttpResponseMessage response, string? property, Person person)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        var list = property is null ? root : root.GetProperty(property);
        return list.EnumerateArray().Any(r => r.GetProperty("userId").GetGuid() == person.Id);
    }

    private static string? Named(List<JsonElement> people, Person person) =>
        people.Single(p => p.GetProperty("userId").GetGuid() == person.Id).GetProperty("userName").GetString();

    private static void AssertNoAddress(string body, Scene s)
    {
        body.Should().NotContain(Domain);
        foreach (var person in new[] { s.ModeratorWithoutName, s.ModeratorWithFullName, s.ListedWithoutName, s.ListedWithFullName })
        {
            body.Should().NotContain(person.UserName);
        }
    }

    private async Task<Person> LegacyAsync(string prefix, string? first, string? family)
    {
        var userName = $"{prefix}-{Guid.NewGuid():N}"[..20] + Domain;
        var account = await _factory.CreateAccountAsync(prefix, Ct, userName: userName);
        await _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == account.Id);
            profile.Update(profile.ToValues() with { FirstName = first, FamilyName = family }).IsSuccess.Should().BeTrue();
        }, Ct);
        return new Person(await _factory.SignInAsync(account, Ct), account.Id, userName);
    }

    private async Task<Scene> SceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Names community");
        var own = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);

        async Task<Person> PersonAsync(string prefix, params string[] roles)
        {
            var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles);
            return new Person(client, account.Id, account.UserName);
        }

        var sysAdmin = await PersonAsync("nv-sys", Roles.Admin);
        var communityAdmin = await PersonAsync("nv-cadmin");
        var moderator = await PersonAsync("nv-mod");
        var member = await PersonAsync("nv-member");
        var developer = await PersonAsync("nv-dev", Roles.Developer);
        var modWithoutName = await LegacyAsync("leg-mod-a", null, null);
        var modWithName = await LegacyAsync("leg-mod-b", "Ada", "Lovelace");
        var listedWithoutName = await LegacyAsync("leg-mem-a", null, null);
        var listedWithName = await LegacyAsync("leg-mem-b", "Ada", "Lovelace");
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        foreach (var person in new[] { moderator, member, modWithoutName, modWithName, listedWithoutName, listedWithName })
        {
            await _factory.AddMembershipAsync(community.Id, person.Id, CommunityRole.Member, Ct);
            await _factory.AddGroupMemberAsync(own.Id, person.Id, Ct);
        }

        foreach (var person in new[] { moderator, modWithoutName, modWithName })
        {
            await _factory.AssignModeratorAsync(own.Id, person.Id, Ct);
        }

        return new Scene(community, own, sysAdmin, communityAdmin, moderator, member, developer, modWithoutName, modWithName, listedWithoutName, listedWithName);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteNameVisibilityTests(SqliteApiFactory factory) : NameVisibilityTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNameVisibilityTests(PostgresApiFactory factory) : NameVisibilityTests(factory), IClassFixture<PostgresApiFactory>;
