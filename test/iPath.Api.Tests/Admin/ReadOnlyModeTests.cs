using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// S1, rules R1 to R5 of the S1 report (project archive): read-only mode is enforced by ONE middleware, not by the UI band. Break checks: skip
// the middleware for one write (the every-route test turns red); exempt a developer or a community admin (the role tests); let sign-in
// through only when the flag is off (the sign-in test).
public abstract partial class ReadOnlyModeTests(ApiFactory factory)
{
    private const string Message = "Moving the server until 14:00, please come back later.";

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Write_WhileReadOnly_503WithTheMessage_AndNothingIsSaved()
    {
        var (user, account) = await _factory.SignedInClientAsync("rouser", Ct);
        var version = (await user.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!.Version;
        await WithReadOnlyAsync(true, Message);

        try
        {
            var response = await user.PutAsJsonAsync("/api/account/profile", new { version, firstName = "Blocked", familyName = "Write" }, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await response.Content.ReadAsStringAsync(Ct)).Should().Contain(Message);
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }

        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct))).FirstName.Should().NotBe("Blocked");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Write_WhileReadOnlyWithNoMessage_AnswersTheDefaultSentence()
    {
        var (user, _) = await _factory.SignedInClientAsync("rodefault", Ct);
        await WithReadOnlyAsync(true, null);

        try
        {
            var response = await user.PostAsJsonAsync("/api/feedback", new { text = "x", context = new { commit = "abc" } }, Ct);

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await response.Content.ReadAsStringAsync(Ct)).Should().Contain(SystemSettings.DefaultReadOnlyMessage);
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reads_AndTheHealthEndpoint_WorkWhileReadOnly()
    {
        var (user, _) = await _factory.SignedInClientAsync("roread", Ct);
        await WithReadOnlyAsync(true, Message);

        try
        {
            (await user.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await user.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await user.GetAsync("/health", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            using var anonymous = _factory.CreateBrowser();
            (await anonymous.GetAsync("/health", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await anonymous.GetFromJsonAsync<SystemStatusDto>("/api/system/status", JsonOptions, Ct))!.Should().BeEquivalentTo(new { ReadOnly = true, ReadOnlyMessage = Message });
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemAdmin_IsExempt_AndCanSwitchItOffAgain()
    {
        var (admin, _) = await _factory.SignedInClientAsync("roadmin", Ct, Roles.Admin);
        var (user, _) = await _factory.SignedInClientAsync("roafter", Ct);
        await WithReadOnlyAsync(true, Message);

        var settings = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var off = await admin.PutAsJsonAsync("/api/admin/settings", settings with { ReadOnly = false }, Ct);

        off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        (await user.PostAsJsonAsync("/api/feedback", new { text = "back again", context = new { commit = "abc" } }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "the flag counts from the next request");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("developer")]
    [InlineData("communityAdmin")]
    [InlineData("plain")]
    public async Task Write_ByEveryoneButASystemAdmin_IsRefused(string who)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "RoRoles");
        var (client, account) = await _factory.SignedInClientAsync($"ro{who}".ToLowerInvariant(), Ct, who == "developer" ? [Roles.Developer] : []);
        if (who == "communityAdmin")
        {
            await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);
        }

        await WithReadOnlyAsync(true, Message);

        try
        {
            var response = await client.PostAsJsonAsync("/api/feedback", new { text = "x", context = new { commit = "abc" } }, Ct);

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemAdminWhoCannotAct_IsNotExempt()
    {
        var (admin, account) = await _factory.SignedInClientAsync("rolocked", Ct, Roles.Admin);
        await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);
        await WithReadOnlyAsync(true, Message);

        try
        {
            var response = await admin.PostAsJsonAsync("/api/feedback", new { text = "x", context = new { commit = "abc" } }, Ct);

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SignIn_AndSignOut_StayOpen_ButRegistrationAndPasswordResetAreRefused()
    {
        var account = await _factory.CreateAccountAsync("rosignin", Ct);
        await WithReadOnlyAsync(true, Message);

        try
        {
            using var browser = _factory.CreateBrowser();
            var login = await browser.LoginAsync(account.Email, account.Password, Ct);
            var logout = await browser.PostAsync("/api/account/logout", null, Ct);
            var register = await browser.PostAsJsonAsync("/api/account/register", new { email = "ro@example.test", userName = "rouser1", password = "Long-Enough-Pass-1!", firstName = "A", familyName = "B" }, Ct);
            var forgot = await browser.PostAsJsonAsync("/api/account/password/forgot", new { email = account.Email }, Ct);

            login.StatusCode.Should().Be(HttpStatusCode.NoContent, await login.Content.ReadAsStringAsync(Ct));
            logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
            await Accounts.AccountTests.AssertProblemAsync(register, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            await Accounts.AccountTests.AssertProblemAsync(forgot, HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    // The exempt routes by name (S1 review M1, m1, terms decision): sign-in and sign-out, accepting the terms, a live room's in-memory leave /
    // sync / presenter, and the searches that are POST only to keep the text out of the address (no query writes). Room start, join, case, close
    // and invite, feedback export and every other write stay refused.
    private static readonly string[] Exempt =
    [
        "POST /api/account/login", "POST /api/account/logout", "POST /api/account/password/legacy", "POST /api/account/terms",
        "POST /api/rooms/{id:guid}/leave", "POST /api/rooms/{id:guid}/sync", "POST /api/rooms/{id:guid}/presenter",
        // AUDIO1: the room's audio is live state, not content: join, leave, credentials and signalling stay allowed.
        "POST /api/rooms/{id:guid}/audio/join", "POST /api/rooms/{id:guid}/audio/leave", "POST /api/rooms/{id:guid}/audio/credentials", "POST /api/rooms/{id:guid}/audio/signal",
        // AUDIO2: the owner's voice-room switch is live state of the room as well.
        "POST /api/rooms/{id:guid}/audio/switch",
        // ROOMCHAT1: the room's chat lives only in the room's memory.
        "POST /api/rooms/{id:guid}/chat",
        // MOB3: the phone's sync only reads (it is a POST for its id lists).
        "POST /api/sync",
        "POST /api/admin/users/search", "POST /api/admin/users/counts", "POST /api/admin/events/search", "POST /api/admin/events/counts", "POST /api/errors/search", "POST /api/admin/mail/log/search", "POST /api/admin/mail/log/counts", "POST /api/admin/email-import/log/search", "POST /api/admin/email-import/log/counts",
        "POST /api/admin/feedback/search",
        // MOB1: removing a device is a security action that ends access, so it stays allowed (creating a code and pairing are refused).
        "DELETE /api/devices/{id:guid}", "DELETE /api/devices/self", "DELETE /api/devices/self/push-token",
        "POST /api/admin/users/{id:guid}/group-memberships/search", "POST /api/admin/users/{id:guid}/group-choices",
        "POST /api/admin/users/{id:guid}/community-memberships/search", "POST /api/admin/users/{id:guid}/community-choices",
        "POST /api/groups/{id:guid}/member-rows/search", "POST /api/groups/{id:guid}/member-candidates",
        "POST /api/communities/{id:guid}/member-rows/search", "POST /api/communities/{id:guid}/member-candidates",
        // TOKEN1: revoking an API token ends access, like removing a device.
        "DELETE /api/admin/api-tokens/{id:guid}",
        "DELETE /api/account/api-tokens/{id:guid}",
        // UPLINK1: revoking an upload link ends access, like the two above.
        "DELETE /api/cases/{id:guid}/upload-links/{linkId:guid}",
    ];

    // The middleware is global; this pins that no write route escapes it and that the exempt ones are exactly the list above.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryWriteRoute_IsRefused_ExceptTheSignInRoutes()
    {
        var (user, _) = await _factory.SignedInClientAsync("roevery", Ct);
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Pattern: e.RoutePattern.RawText!, Exempt: e.Metadata.GetMetadata<ReadOnlyExempt>() is not null)))
            .Where(r => r.Method is not ("GET" or "HEAD" or "OPTIONS"))
            .ToList();
        await WithReadOnlyAsync(true, Message);

        try
        {
            routes.Where(r => r.Exempt).Select(r => $"{r.Method} {r.Pattern}").Should().BeEquivalentTo(Exempt);
            routes.Should().HaveCountGreaterThan(40);
            foreach (var route in routes.Where(r => !r.Exempt))
            {
                using var request = new HttpRequestMessage(new HttpMethod(route.Method), Fill(route.Pattern));
                var response = await user.SendAsync(request, Ct);
                response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, $"{route.Method} {route.Pattern} must be refused while read-only");
            }
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    // M1: the log matters most while the server is being moved; a developer who is no admin still reads it, and so does a community admin the
    // member grid; the writes next to them are refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadOnlySearches_AreNotRefused_ForADeveloperAndACommunityAdmin_ButExportAndRoomStartAre()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "RoSearch");
        var (developer, _) = await _factory.SignedInClientAsync("rodevlog", Ct, [Roles.Developer]);
        var (communityAdmin, account) = await _factory.SignedInClientAsync("rocadmin", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);
        await WithReadOnlyAsync(true, Message);

        try
        {
            (await developer.PostAsJsonAsync("/api/admin/events/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await developer.PostAsJsonAsync("/api/admin/events/counts", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await developer.PostAsJsonAsync("/api/admin/feedback/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await communityAdmin.PostAsJsonAsync($"/api/communities/{community.Id}/member-rows/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await developer.PostAsJsonAsync("/api/admin/feedback/export", new { ids = (Guid[]?)null }, Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await developer.PostAsJsonAsync("/api/rooms/", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            // A live room's sync reaches its handler (an unknown room: 404 or a refusal of the body), never the read-only 503.
            (await developer.PostAsJsonAsync($"/api/rooms/{Guid.NewGuid()}/sync", new { }, Ct)).StatusCode.Should().NotBe(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }
    }

    // the architect: read-only is for site maintenance, not for the operator. Background work does not go through HTTP: the daily cleanup runs.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BackgroundCleanup_IsNotBlockedWhileReadOnly()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "RoCleanup");
        var group = await _factory.CreateGroupAsync(community.Id, Domain.Groups.GroupMembershipMode.Inherit, Ct);
        var (_, owner) = await _factory.SignedInClientAsync("rocleanup", Ct);
        var draft = await _factory.CreateCaseAsync(group.Id, owner.Id, Domain.Cases.CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, _factory.Time.GetUtcNow() - TimeSpan.FromDays(400)), Ct);
        await WithReadOnlyAsync(true, Message);

        try
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var cleanup = scope.ServiceProvider.GetServices<iPath.Infrastructure.Jobs.IDailyCleanup>().Single(c => c.Name == "DraftPurge");
            await cleanup.RunAsync(scope.ServiceProvider, Ct);
        }
        finally
        {
            await WithReadOnlyAsync(false, null);
        }

        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.Id == draft.Id, Ct))).Should().BeFalse();
    }

    private static string Fill(string pattern) => RouteParameter().Replace(pattern, m => m.Value.Contains(":guid", StringComparison.Ordinal) ? Guid.NewGuid().ToString() : m.Value.Contains(":int", StringComparison.Ordinal) ? "1" : "x");

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex RouteParameter();

    private Task WithReadOnlyAsync(bool on, string? message) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on, ReadOnlyMessage = message }, _factory.Time.GetUtcNow());
        },
        Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteReadOnlyModeTests(SqliteApiFactory factory) : ReadOnlyModeTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresReadOnlyModeTests(PostgresApiFactory factory) : ReadOnlyModeTests(factory), IClassFixture<PostgresApiFactory>;
