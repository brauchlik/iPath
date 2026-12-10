using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Communities;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Communities;

// X12 and S1, rules V2 to V5 and S1 to S5 of the S1 report (project archive): the community's, the profile's and the system settings' one save
// request, each carrying the version of its read. Who may call each is a matrix row; these tests cover what the calls do.
public abstract class SettingsVersionTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_TwoPagesOpenOnTheSameVersion_TheSecondGets409AndTheFirstSurvives()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cver");
        var opened = await ReadAsync(admin, community);
        Tick();

        var first = await PutAsync(admin, community, opened, description: "From the first page.");
        var second = await PutAsync(admin, community, opened, description: "From the second page.");

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        await AssertConflictAsync(second);
        (await ReadAsync(admin, community)).Description.Should().Be("From the first page.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_AfterAGeneralFormSave_AStalePageGets409()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cform");
        var opened = await ReadAsync(admin, community);
        Tick();
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("cver"), Ct);
        (await admin.PutAsJsonAsync($"/api/communities/{community}/general-form", new { questionnaireId = form }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var stale = await PutAsync(admin, community, opened, description: "Stale.");

        await AssertConflictAsync(stale);
        (await ReadAsync(admin, community)).Description.Should().NotBe("Stale.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_TheSavedVersionIsTheNextPagesToken()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cnext");
        var opened = await ReadAsync(admin, community);
        Tick();

        var first = await (await PutAsync(admin, community, opened, description: "One.")).Content.ReadFromJsonAsync<CommunityDto>(JsonOptions, Ct);
        var second = await PutAsync(admin, community, first!, description: "Two.");

        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(admin, community)).Description.Should().Be("Two.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_VersionMissing_400AndNothingChanges()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cmissing");
        var opened = await ReadAsync(admin, community);
        Tick();

        var response = await admin.PutAsJsonAsync($"/api/communities/{community}", Body(opened, description: "No version.", version: null), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Settings.VersionRequired");
        (await ReadAsync(admin, community)).Description.Should().Be(opened.Description);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_GraceTimeAndStorageProfile_SavedWithTheOtherFieldsAndShownBack()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cgrace");
        var opened = await ReadAsync(admin, community);
        Tick();

        var response = await PutAsync(admin, community, opened, description: "With the grace time.", grace: 45, storageProfile: "local");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var read = await ReadAsync(admin, community);
        read.Should().BeEquivalentTo(new { Description = "With the grace time.", CommentGraceMinutes = 45, StorageProfile = "local" });
        read.StorageProfiles.Should().Contain("local");
        (await _factory.FindCommunityAsync(community, Ct)).Should().BeEquivalentTo(new { CommentGraceMinutes = 45, StorageProfile = "local" });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unknown", "Community.StorageProfileUnknown")]
    [InlineData("grace", "Community.InvalidCommentGrace")]
    public async Task Community_BadStorageProfileOrGrace_400AndNothingElseIsSaved(string bad, string code)
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cbad");
        var opened = await ReadAsync(admin, community);
        Tick();

        var response = await PutAsync(
            admin,
            community,
            opened,
            description: "Would be saved.",
            grace: bad == "grace" ? 99999 : null,
            storageProfile: bad == "unknown" ? "no-such-profile" : null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await ReadAsync(admin, community)).Should().BeEquivalentTo(new { opened.Description, opened.Version });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("grace")]
    [InlineData("storageProfile")]
    public async Task Community_AdminOfTheCommunity_MayNotChangeTheSystemAdminFields_ButMaySendThemUnchanged(string field)
    {
        var (sysAdmin, community) = await SystemAdminAndCommunityAsync("cadmin");
        var (communityAdmin, account) = await _factory.SignedInClientAsync("cadminown", Ct);
        await _factory.AddMembershipAsync(community, account.Id, CommunityRole.Admin, Ct);
        var opened = await ReadAsync(sysAdmin, community);
        Tick();

        var unchanged = await PutAsync(communityAdmin, community, opened, description: "By the community admin.");
        var refused = await PutAsync(
            communityAdmin,
            community,
            await ReadAsync(communityAdmin, community),
            description: "Must not be saved.",
            grace: field == "grace" ? 10 : null,
            storageProfile: field == "storageProfile" ? "local" : null);

        unchanged.StatusCode.Should().Be(HttpStatusCode.OK, await unchanged.Content.ReadAsStringAsync(Ct));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadAsync(sysAdmin, community)).Description.Should().Be("By the community admin.");
        var (plain, _) = await _factory.SignedInClientAsync("cadminplain", Ct);
        (await ReadAsync(plain, community)).StorageProfiles.Should().BeEmpty("only the system admin sees the choices");
        (await ReadAsync(communityAdmin, community)).StorageProfiles.Should().BeEmpty("rule C1: the profile is a system admin matter");
        (await ReadAsync(sysAdmin, community)).StorageProfiles.Should().Contain("local");
    }

    // S1 review M2: a profile removed from the configuration must not lock the community's other settings; the value is kept.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_StoredProfileNoLongerConfigured_StillSavesTheOtherFields_AndKeepsTheValue()
    {
        var (admin, community) = await SystemAdminAndCommunityAsync("cgone");
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == community).SetStorageProfile("gone-profile", _factory.Time.GetUtcNow()), Ct);
        var opened = await ReadAsync(admin, community);
        Tick();

        var response = await PutAsync(admin, community, opened, description: "Saved while the profile is gone.");
        var changeToAnotherUnknown = await PutAsync(admin, community, await ReadAsync(admin, community), description: "x", storageProfile: "other-gone");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(admin, community)).Should().BeEquivalentTo(new { Description = "Saved while the profile is gone.", StorageProfile = "gone-profile" });
        changeToAnotherUnknown.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a CHANGE to an unknown profile is still refused");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_TwoPagesOpenOnTheSameVersion_TheSecondGets409AndTheFirstSurvives()
    {
        var (client, account) = await _factory.SignedInClientAsync("pver", Ct);
        var (admin, _) = await _factory.SignedInClientAsync("pveradmin", Ct, Roles.Admin);
        var opened = (await client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!.Version;
        Tick();

        var own = await client.PutAsJsonAsync("/api/account/profile", new { version = opened, firstName = "Own", familyName = "Page" }, Ct);
        var byAdmin = await admin.PutAsJsonAsync($"/api/users/{account.Id}/profile", new { version = opened, firstName = "Admin", familyName = "Page" }, Ct);

        own.StatusCode.Should().Be(HttpStatusCode.OK, await own.Content.ReadAsStringAsync(Ct));
        await AssertConflictAsync(byAdmin);
        (await client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!.FirstName.Should().Be("Own");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_TheSavedVersionIsTheNextPagesToken_OnBothDatabases()
    {
        var (client, _) = await _factory.SignedInClientAsync("pnext", Ct);
        var opened = (await client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!;
        Tick();

        var first = await (await client.PutAsJsonAsync("/api/account/profile", new { version = opened.Version, firstName = "One", familyName = "Save" }, Ct)).Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, Ct);
        var stored = (await client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!;
        var second = await client.PutAsJsonAsync("/api/account/profile", new { version = first!.Version, firstName = "Two", familyName = "Save" }, Ct);

        first.Version.Should().NotBe(opened.Version).And.Be(stored.Version, "the answer carries the token a later read shows");
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_NothingChanged_TheVersionStays()
    {
        var (client, _) = await _factory.SignedInClientAsync("psame", Ct);
        var opened = (await client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!;
        Tick();

        var answer = await (await client.PutAsJsonAsync("/api/account/profile", new { version = opened.Version, firstName = opened.FirstName, familyName = opened.FamilyName }, Ct)).Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, Ct);

        answer!.Version.Should().Be(opened.Version);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Profile_VersionMissing_400AndNothingChanges(bool ownRoute)
    {
        var (client, account) = await _factory.SignedInClientAsync("pmissing", Ct);
        var url = ownRoute ? "/api/account/profile" : $"/api/users/{account.Id}/profile";
        var before = (await client.GetFromJsonAsync<ProfileDto>(url, JsonOptions, Ct))!;

        var response = await client.PutAsJsonAsync(url, new { firstName = "Missing", familyName = "Version" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Settings.VersionRequired");
        (await client.GetFromJsonAsync<ProfileDto>(url, JsonOptions, Ct))!.FirstName.Should().Be(before.FirstName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_NoRow_ReadAsTheDefaultsAndSavedByTheFirstPut()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysdefaults", Ct, Roles.Admin);
        await _factory.SaveAsync(db => db.SystemSettings.RemoveRange(db.SystemSettings), Ct);

        var read = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        var saved = await admin.PutAsJsonAsync("/api/admin/settings", read with { ContactAddress = "help@example.test", DraftRetentionDays = 14 }, Ct);

        read.Should().BeEquivalentTo(new { DefaultCommunityId = (Guid?)null, DraftRetentionDays = 30, EventLogRetentionDays = 365, ReadOnly = false, ReadOnlyMessage = (string?)null, Version = "0" });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.Should().BeEquivalentTo(new { ContactAddress = "help@example.test", DraftRetentionDays = 14 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_TwoPagesOpenOnTheSameVersion_TheSecondGets409AndTheFirstSurvives()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysstale", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();

        var first = await admin.PutAsJsonAsync("/api/admin/settings", opened with { EventLogRetentionDays = 100 }, Ct);
        var second = await admin.PutAsJsonAsync("/api/admin/settings", opened with { DraftRetentionDays = 7 }, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        await AssertConflictAsync(second);
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.Should().BeEquivalentTo(new { EventLogRetentionDays = 100, DraftRetentionDays = opened.DraftRetentionDays });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_TheSavedVersionIsTheNextPagesToken()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysnext", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();

        var first = await (await admin.PutAsJsonAsync("/api/admin/settings", opened with { DraftRetentionDays = 21 }, Ct)).Content.ReadFromJsonAsync<SystemSettingsDto>(JsonOptions, Ct);
        var stored = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.Version;
        var second = await admin.PutAsJsonAsync("/api/admin/settings", first! with { DraftRetentionDays = 22 }, Ct);

        first!.Version.Should().NotBe(opened.Version).And.Be(stored, "the answer carries the token a later read shows");
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_VersionMissing_400()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysmissing", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();

        var response = await admin.PutAsJsonAsync("/api/admin/settings", opened with { Version = string.Empty }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Settings.VersionRequired");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("contact", "Settings.ContactAddress")]
    [InlineData("draftZero", "Settings.DraftRetention")]
    [InlineData("draftHuge", "Settings.DraftRetention")]
    [InlineData("logZero", "Settings.EventLogRetention")]
    [InlineData("log89", "Settings.EventLogRetention")]
    [InlineData("contactBcc", "Settings.ContactAddress")]
    [InlineData("contactQuoted", "Settings.ContactAddress")]
    [InlineData("message", "Settings.ReadOnlyMessage")]
    [InlineData("languages", "Settings.Languages")]
    public async Task SystemSettings_ValueOutOfRange_400AndNothingChanges(string bad, string code)
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysbad", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();
        var body = bad switch
        {
            "contact" => opened with { ContactAddress = "not an address" },
            "draftZero" => opened with { DraftRetentionDays = 0 },
            "draftHuge" => opened with { DraftRetentionDays = 100_000 },
            "logZero" => opened with { EventLogRetentionDays = 0 },
            "log89" => opened with { EventLogRetentionDays = 89 },
            "contactBcc" => opened with { ContactAddress = "x?bcc=someone@example.test" },
            "contactQuoted" => opened with { ContactAddress = "\"x?bcc=someone@example.test\"@example.test" },
            "message" => opened with { ReadOnlyMessage = new string('x', 501) },
            _ => opened with { ActiveLanguages = ["de", "not a code"] },
        };

        var response = await admin.PutAsJsonAsync("/api/admin/settings", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.Version.Should().Be(opened.Version);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_LanguagesAlwaysContainEnglish_AndTheAuditNamesFieldsNotTexts()
    {
        var (admin, account) = await _factory.SignedInClientAsync("sysaudit", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();
        const string message = "Back at noon (a private note that must not be logged).";

        var response = await admin.PutAsJsonAsync("/api/admin/settings", opened with { ActiveLanguages = ["fr", "de"], ReadOnlyMessage = message }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.ActiveLanguages.Should().Equal("de", "en", "fr");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "SettingsChanged" && e.UserId == account.Id.ToString()).ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Payload.Should().Contain("ReadOnlyMessage").And.Contain("ActiveLanguages").And.NotContain(message);
    }

    // PWSET1: the setting is off by default, saves with the page, comes back, and is audited by field name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_AdminSetsImportedPasswords_OffByDefault_SavesAndIsAudited()
    {
        var (admin, account) = await _factory.SignedInClientAsync("sysimportedpw", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        opened.AdminSetsImportedPasswords.Should().BeFalse();
        Tick();

        var on = await admin.PutAsJsonAsync("/api/admin/settings", opened with { AdminSetsImportedPasswords = true }, Ct);
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        var saved = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        saved.AdminSetsImportedPasswords.Should().BeTrue();
        Tick();
        (await admin.PutAsJsonAsync("/api/admin/settings", saved with { AdminSetsImportedPasswords = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "SettingsChanged" && e.UserId == account.Id.ToString()).ToListAsync(Ct));
        audit.Should().HaveCount(2).And.OnlyContain(e => e.Payload.Contains("AdminSetsImportedPasswords"));
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.AdminSetsImportedPasswords.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemStatus_Anonymous_ShowsOnlyTheBandTheLanguagesAndTheContactAddress()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sysstatus", Ct, Roles.Admin);
        var opened = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
        Tick();
        await admin.PutAsJsonAsync("/api/admin/settings", opened with { ContactAddress = "private@example.test", ReadOnly = true, ReadOnlyMessage = "Back at noon.", ActiveLanguages = ["de"] }, Ct);
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.GetAsync("/api/system/status", Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        await admin.PutAsJsonAsync("/api/admin/settings", (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))! with { ReadOnly = false }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        System.Text.Json.JsonDocument.Parse(text).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("readOnly", "readOnlyMessage", "activeLanguages", "contactAddress", "uiBuild", "version", "commit", "builtOn", "environmentName", "manualUrl", "converterUrl", "converterOpen");
        text.Should().Contain("Back at noon.").And.Contain("private@example.test", "the contact address is public by design: Help shows it");
        (await anonymous.GetFromJsonAsync<SystemStatusDto>("/api/system/status", JsonOptions, Ct))!.Should().BeEquivalentTo(new { ReadOnly = false, ReadOnlyMessage = (string?)null });
    }

    private async Task<(HttpClient Admin, Guid Community)> SystemAdminAndCommunityAsync(string name)
    {
        var (admin, _) = await _factory.SignedInClientAsync($"{name}sys", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, name);
        return (admin, community.Id);
    }

    private static async Task<CommunityDto> ReadAsync(HttpClient client, Guid community) =>
        (await client.GetFromJsonAsync<CommunityDto>($"/api/communities/{community}", JsonOptions, Ct))!;

    private static object Body(CommunityDto read, string? description, int? version, int? grace = null, string? storageProfile = null) => new
    {
        version,
        name = read.Name,
        description = description ?? read.Description,
        slug = read.Slug,
        portalText = read.PortalText,
        acceptsRegistrations = read.AcceptsRegistrations,
        commentGraceMinutes = grace ?? read.CommentGraceMinutes,
        storageProfile = storageProfile ?? read.StorageProfile,
    };

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid community, CommunityDto read, string? description, int? grace = null, string? storageProfile = null) =>
        client.PutAsJsonAsync($"/api/communities/{community}", Body(read, description, read.Version, grace, storageProfile), Ct);

    private static async Task AssertConflictAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
    }

    // The test clock stands still; the profile's and the system settings' tokens are timestamps, so each save needs its own moment.
    private void Tick() => _factory.Time.Advance(TimeSpan.FromSeconds(1));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSettingsVersionTests(SqliteApiFactory factory) : SettingsVersionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresSettingsVersionTests(PostgresApiFactory factory) : SettingsVersionTests(factory), IClassFixture<PostgresApiFactory>;
