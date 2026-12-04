using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Accounts;

// Admin P1: the profile is one json column, and the full profile (address, phone) is for the person and a system admin only.
// Break check: let any signed-in caller through in UserProfileAccess.AuthorizeAsync and the visibility rows turn red.
public abstract class UserProfileTests(ApiFactory factory)
{
    private static readonly ProfileValues Filled =
        new("Anna", "Muster", "AM", "Breast pathology", "Test Hospital", "000 00 00", "Teststreet 1", "0000", "Testville", "Testland", "Consultant", true);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_PutThenGet_RoundTripsEveryFieldThroughTheJsonColumn()
    {
        var (client, account) = await _factory.SignedInClientAsync("profjson", Ct);
        var body = new
        {
            firstName = "Anna", familyName = "Muster", initials = "AM", specialisation = "Breast pathology", organisation = "Test Hospital",
            phone = "000 00 00", street = "Teststreet 1", postalCode = "0000", city = "Testville", country = "Testland", title = "Consultant",
            isConsultant = true,
        };

        (await client.PutProfileAsync($"/api/users/{account.Id}/profile", body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var read = JsonNode.Parse(await client.GetStringAsync($"/api/users/{account.Id}/profile", Ct))!.AsObject();
        read["phone"]!.GetValue<string>().Should().Be("000 00 00");
        read["isConsultant"]!.GetValue<bool>().Should().BeTrue();
        read["city"]!.GetValue<string>().Should().Be("Testville");
        var own = JsonNode.Parse(await client.GetStringAsync("/api/account/profile", Ct))!.AsObject();
        own["street"]!.GetValue<string>().Should().Be("Teststreet 1");
        var stored = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct));
        stored.Data.Organisation.Should().Be("Test Hospital");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, HttpStatusCode.NotFound)]
    [InlineData(D1Role.Member, HttpStatusCode.NotFound)]
    [InlineData(D1Role.Moderator, HttpStatusCode.NotFound)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    public async Task FullProfile_OfAnotherPerson_OnlyTheSystemAdminSees(D1Role caller, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var response = await scene.Clients[caller].GetAsync($"/api/users/{person}/profile", Ct);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.OK)
        {
            (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("000 00 00");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FullProfile_ThePersonThemself_Sees()
    {
        var (client, account) = await _factory.SignedInClientAsync("profself", Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(Filled), Ct);

        var response = await client.GetAsync($"/api/users/{account.Id}/profile", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("000 00 00");
    }

    // The same shared-group member who gets the business card never sees the phone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_ForASharedGroupMember_HasNoPhoneOrAddress()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var card = await scene.Clients[D1Role.Member].GetAsync($"/api/users/{person}/card?groupId={scene.Group}", Ct);

        card.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await card.Content.ReadAsStringAsync(Ct);
        text.Should().NotContain("000 00 00").And.NotContain("Teststreet").And.Contain("Breast pathology");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Member)]
    [InlineData(D1Role.CommunityAdmin)]
    public async Task UpdateProfile_OfAnotherPerson_ByNonAdmin_ChangesNothing(D1Role caller)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var response = await scene.Clients[caller].PutProfileAsync($"/api/users/{person}/profile", new { firstName = "Evil", familyName = "Edit" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var stored = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == person, Ct));
        stored.Data.FirstName.Should().Be("Anna");
    }

    // Fix round N3 (X1b at the HTTP edge): a profile PUT without isConsultant leaves the flag as it is, on both routes.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateProfile_WithoutIsConsultant_KeepsTheFlag(bool ownRoute)
    {
        var (client, account) = await _factory.SignedInClientAsync("profkeep", Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(db.UserProfiles.Single(p => p.Id == account.Id).ToValues() with { IsConsultant = true }), Ct);
        var body = new { firstName = "Kept", familyName = "Flag" };

        var response = ownRoute
            ? await client.PutProfileAsync("/api/account/profile", body, Ct)
            : await client.PutProfileAsync($"/api/users/{account.Id}/profile", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct))).IsConsultant.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UpdateProfile_BySystemAdmin_ChangesIt()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var response = await scene.Clients[D1Role.SystemAdmin].PutProfileAsync($"/api/users/{person}/profile", new { firstName = "Berta", familyName = "Muster", isConsultant = false }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == person, Ct));
        stored.Data.FirstName.Should().Be("Berta");
        stored.Data.Phone.Should().BeNull("PUT replaces every field");
    }

    private async Task<Guid> NewPersonAsync(D1Scene scene)
    {
        var account = await _factory.CreateAccountAsync("profperson", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(Filled), Ct);
        return account.Id;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteUserProfileTests(SqliteApiFactory factory) : UserProfileTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresUserProfileTests(PostgresApiFactory factory) : UserProfileTests(factory), IClassFixture<PostgresApiFactory>;
