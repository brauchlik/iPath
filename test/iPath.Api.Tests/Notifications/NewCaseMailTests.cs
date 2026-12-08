using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Application.Notifications;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// NOTIF2: one mail per new case to each person who gets the case's "new case" event, subject "New case: <body site> · <material>". Break checks: mail a
// person whose body-site or case-type filter does not match (the filter row of the recipients test); mail a daily-summary person (the same row); put the
// title, subtitle, accession number, text, an unlisted case type or a person into a model (the marker test); ignore the community setting (the subject
// test); skip the hourly cap (the cap test).
public abstract class NewCaseMailTests(ApiFactory factory)
{
    private const string Marker = "NOTIF2-DISTINCTIVE-MARKER";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, TestAccount Account);

    private sealed record Scene(Guid Community, Guid Group, string CommunityName, string GroupName, Person Publisher);

    // One group; the publisher sends cases. A: default. B: new-case source off. C: daily summary. D: body-site filter that does not match (C91 against C92.0).
    // E: case-type filter that does not match. F: both filters match, mails in German. G: not a member. H: the body-site filter of the profile matches, the
    // group uses its own (empty) list.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_OneMailPerMatchingSubscriber_FiltersSummaryAndNonMembersKeepOut_SubjectNamesBodySiteAndMaterial()
    {
        var s = await SceneAsync("nc-recip");
        var a = await MemberAsync(s, "nc-a");
        var b = await MemberAsync(s, "nc-b");
        var c = await MemberAsync(s, "nc-c");
        var d = await MemberAsync(s, "nc-d");
        var e = await MemberAsync(s, "nc-e");
        var f = await MemberAsync(s, "nc-f");
        var g = await SignedAsync("nc-g");
        var h = await MemberAsync(s, "nc-h");
        await SubscribeAsync(b, s.Group, newCase: false);
        await SubscribeAsync(c, s.Group, summary: true);
        await SubscribeAsync(d, s.Group, sites: ["C91"], useProfile: false);
        await SubscribeAsync(e, s.Group, caseTypes: ["cytology"], useProfile: false);
        await SubscribeAsync(f, s.Group, sites: ["C92"], caseTypes: ["Biopsy", "resection"], useProfile: false);
        await SetProfileAsync(f, mailLanguage: "de");
        await SetProfileAsync(h, sites: ["C92"], caseTypes: ["biopsy"]);
        await SubscribeAsync(h, s.Group, sites: ["C91"], useProfile: true);

        await PublishAsync(s, caseType: "biopsy", site: "C92.0");

        foreach (var person in new[] { a, f, h })
        {
            (await NewCaseMailCountAsync(person)).Should().Be(1, person.Account.UserName);
        }

        foreach (var person in new[] { s.Publisher, b, c, d, e, g })
        {
            (await NewCaseMailCountAsync(person)).Should().Be(0, person.Account.UserName);
        }

        // The mails arrive as the templates render them: the recipient's language, for the body site and the material.
        var forA = await MessageAsync(a, "New case: Sample site two, part zero · Biopsy");
        forA.Text.Should().Contain(s.GroupName).And.Contain(s.CommunityName).And.Contain($"{ApiFactory.PublicBaseUrl}cases/");
        forA.HTML.Should().Contain($"{ApiFactory.PublicBaseUrl}cases/");
        await MessageAsync(f, "Neuer Fall: Beispielort zwei, Teil null · Biopsie");
    }

    // The subject: a case type that is only one of the group's own list is shown, one that is not (an import's or a form's free text) is not; no body site;
    // nothing at all; the community setting off. French for the third language.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_Subject_NoBodySite_ListedCaseType_NothingKnown_SettingOff()
    {
        var s = await SceneAsync("nc-subj");
        var a = await MemberAsync(s, "nc-subj-a");

        await PublishAsync(s, caseType: "cytology", site: null);
        await MessageAsync(a, "New case: Cytology");

        // A group without a case-type list takes any text; it is not one of the known names and not listed, so it is not shown.
        await PublishAsync(s, caseType: Marker, site: "C91");
        await MessageAsync(a, "New case: Sample site one");

        await PublishAsync(s, caseType: null, site: null);
        await MessageAsync(a, $"New case in {s.GroupName}");

        await SetProfileAsync(a, mailLanguage: "fr");
        await PublishAsync(s, caseType: "resection", site: null);
        await MessageAsync(a, "Nouveau cas : Pièce de résection");

        // The group's own list: a value of it is shown as typed.
        await _factory.SaveAsync(db => db.Groups.Single(x => x.Id == s.Group).SetCaseTypes(["Skin biopsy"], _factory.Time.GetUtcNow()), Ct);
        await SetProfileAsync(a, mailLanguage: "en");
        await PublishAsync(s, caseType: "Skin biopsy", site: "C91");
        await MessageAsync(a, "New case: Sample site one · Skin biopsy");

        await _factory.SaveAsync(db => db.Communities.Single(x => x.Id == s.Community).SetCaseDetailsInMailSubject(false, _factory.Time.GetUtcNow()), Ct);
        await PublishAsync(s, caseType: "Skin biopsy", site: "C92.0");
        var off = await MessageAsync(a, $"New case in {s.GroupName}");
        (off.Text + off.HTML).Should().NotContain("C92").And.NotContain("Sample site").And.NotContain("iopsy", "with the setting off nothing of the case is in the mail");
    }

    // The key privacy test: a case whose title, subtitle, accession number, text and (unlisted) case type hold a distinctive string, and a recipient and a
    // publisher with their names: the string and the names are in no model, no subject and no body of any mail of the case.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_TitleSubtitleTextAccessionAndPeople_AreInNoModelSubjectOrBody()
    {
        var s = await SceneAsync("nc-priv");
        var a = await MemberAsync(s, "nc-priv-a");
        var f = await MemberAsync(s, "nc-priv-f");
        await SetProfileAsync(f, mailLanguage: "de");
        var h = await MemberAsync(s, "nc-priv-h");
        await SetProfileAsync(h, mailLanguage: "fr");
        await PublishAsync(s, caseType: Marker + "-TYPE", site: "C92.0", title: Marker + "-TITLE", subtitle: Marker + "-SUB", accession: Marker + "-ACC", description: Marker + "-TEXT");

        foreach (var person in new[] { a, f, h })
        {
            var message = await MessageAsync(person, subject: null);
            var all = message.Subject + message.HTML + message.Text;
            all.Should().NotContain(Marker);
            foreach (var name in new[] { s.Publisher.Account.UserName, a.Account.UserName, f.Account.UserName, h.Account.UserName })
            {
                all.Should().NotContain(name);
            }

            message.Subject.Should().StartWith(person == f ? "Neuer Fall: " : person == h ? "Nouveau cas : " : "New case: ").And.NotContain("\n");
        }
    }

    // Comments stay as they were: a comment on a case makes no mail and no NewCase mail, whatever the case's mails are; the bell row is written as before.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_MakesNoNewCaseMail_AndTheBellRowIsAsBefore()
    {
        var s = await SceneAsync("nc-comment");
        var a = await MemberAsync(s, "nc-comment-a");
        await SubscribeAsync(a, s.Group, anyComment: true);
        var caseId = await PublishAsync(s, caseType: "biopsy", site: null);
        var mailRows = await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(Ct));
        (await NewCaseMailCountAsync(a)).Should().Be(1);

        (await s.Publisher.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A comment." }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct);

        (await NewCaseMailCountAsync(a)).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(Ct))).Should().Be(mailRows, "a comment event is a bell row only");
        var rows = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == a.Account.Id && n.CaseId == caseId).Select(n => n.Kind.ToString()).ToListAsync(Ct));
        rows.Should().BeEquivalentTo(["CaseNew", "CaseComment"]);
    }

    // The cap: a person gets at most PerRecipientPerHour of these mails in an hour; the case over it keeps its bell row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_HourlyCapPerRecipient_TheCaseOverTheCapKeepsOnlyItsBellRow()
    {
        var s = await SceneAsync("nc-cap");
        var a = await MemberAsync(s, "nc-cap-a");
        await _factory.SaveAsync(
            db =>
            {
                for (var i = 0; i < NewCaseMailer.PerRecipientPerHour; i++)
                {
                    var queued = MailMessage.Queue(Guid.CreateVersion7(), NewCaseMail.Name, "en", a.Account.Email, "{}", _factory.Time.GetUtcNow());
                    queued.Value.Should().NotBeNull();
                    db.MailMessages.Add(queued.Value);
                }
            },
            Ct);

        var caseId = await PublishAsync(s, caseType: "biopsy", site: null);

        (await NewCaseMailCountAsync(a)).Should().Be(NewCaseMailer.PerRecipientPerHour, "the case over the cap added no mail");
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.OwnerId == a.Account.Id && n.CaseId == caseId, Ct))).Should().Be(1);
    }

    // The community setting: on when the property is absent, a community admin (and the system admin) switch it, the version moves, a member does not see it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunitySetting_DefaultOn_AdminSwitchesIt_MembersDoNotSeeIt()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "nc-setting");
        var admin = (await _factory.SignedInClientAsync("nc-setting-admin", Ct, Roles.Admin)).Client;
        var (member, memberAccount) = await _factory.SignedInClientAsync("nc-setting-member", Ct);
        await _factory.AddMembershipAsync(community.Id, memberAccount.Id, CommunityRole.Member, Ct);

        var before = await ReadAsync(admin, community.Id);
        before.CaseDetailsInMailSubject.Should().Be(true, "a community made before the setting existed (an absent property) reads as on");

        var off = await PutAsync(admin, community.Id, before, caseDetails: false);
        off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        var after = await ReadAsync(admin, community.Id);
        after.CaseDetailsInMailSubject.Should().Be(false);
        after.Version.Should().Be(before.Version + 1);

        (await PutAsync(admin, community.Id, after, caseDetails: null)).StatusCode.Should().Be(HttpStatusCode.OK, "left out means untouched");
        (await ReadAsync(admin, community.Id)).CaseDetailsInMailSubject.Should().Be(false);
        (await member.GetFromJsonAsync<CommunityDto>($"/api/communities/{community.Id}", Json, Ct))!.CaseDetailsInMailSubject.Should().BeNull();
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().Contain(x => x.Payload.Contains("CaseDetailsInMailSubject") && x.Payload.Contains("\"New\":\"Off\""));
    }

    // The filter in the settings: a group's own case types and the profile default, the effective list, bad values refused, a row that holds only case types is
    // not the default (it is kept), and the mail language.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_CaseTypeFilter_GroupOwnAndProfileDefault_Validation_MailLanguage()
    {
        var s = await SceneAsync("nc-set");
        var a = await MemberAsync(s, "nc-set-a");
        await _factory.SaveAsync(db => db.Groups.Single(x => x.Id == s.Group).SetCaseTypes(["Skin biopsy"], _factory.Time.GetUtcNow()), Ct);

        await SetProfileAsync(a, caseTypes: ["biopsy", "Biopsy", " cytology "]);
        var profile = (await a.Client.GetFromJsonAsync<JsonObject>("/api/users/me/notification-settings", Json, Ct))!;
        profile["caseTypes"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("biopsy", "cytology");

        var inherited = await GroupSubscriptionAsync(a, s.Group);
        inherited["caseTypes"]!.AsArray().Should().BeEmpty();
        inherited["effectiveCaseTypes"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("biopsy", "cytology");
        inherited["groupCaseTypes"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("Skin biopsy");

        await SubscribeAsync(a, s.Group, caseTypes: ["resection"], useProfile: false);
        var own = await GroupSubscriptionAsync(a, s.Group);
        own["isDefault"]!.GetValue<bool>().Should().BeFalse();
        own["caseTypes"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("resection");
        own["effectiveCaseTypes"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("resection");
        own["filterCodes"]!.AsArray().Should().BeEmpty("the body-site list does not show the case types");

        var tooLong = await a.Client.PutAsJsonAsync($"/api/groups/{s.Group}/subscription", new { sources = new { newCase = true, commentOnAnyCase = false, commentOnMyCase = true }, useProfileFilter = false, filterCodes = Array.Empty<string>(), dailySummary = false, caseTypes = new[] { new string('x', 51) } }, Ct);
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await a.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { mailLanguage = "xx" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await a.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { mailLanguage = "FR" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await a.Client.GetFromJsonAsync<JsonObject>("/api/users/me/notification-settings", Json, Ct))!["mailLanguage"]!.GetValue<string>().Should().Be("fr");
        (await a.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { mailLanguage = "" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await a.Client.GetFromJsonAsync<JsonObject>("/api/users/me/notification-settings", Json, Ct))!["mailLanguage"].Should().BeNull();

        (await a.Client.DeleteAsync($"/api/groups/{s.Group}/subscription", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GroupSubscriptionAsync(a, s.Group))["isDefault"]!.GetValue<bool>().Should().BeTrue();
    }

    // ---- helpers ----

    private static readonly System.Text.Json.JsonSerializerOptions Json = D1Scene.JsonOptions;

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "NOTIF2 " + prefix);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var publisher = await SignedAsync(prefix + "-pub");
        await _factory.AddGroupMemberAsync(group.Id, publisher.Account.Id, Ct);
        var names = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == group.Id)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { GroupName = g.Name, CommunityName = c.Name }).SingleAsync(Ct));
        return new Scene(community.Id, group.Id, names.CommunityName, names.GroupName, publisher);
    }

    private async Task<Person> MemberAsync(Scene s, string prefix)
    {
        var person = await SignedAsync(prefix);
        await _factory.AddGroupMemberAsync(s.Group, person.Account.Id, Ct);
        return person;
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Person(client, account);
    }

    private static async Task SubscribeAsync(
        Person person, Guid group, bool newCase = true, bool anyComment = false, bool summary = false, string[]? sites = null, string[]? caseTypes = null, bool useProfile = true)
    {
        var response = await person.Client.PutAsJsonAsync(
            $"/api/groups/{group}/subscription",
            new { sources = new { newCase, commentOnAnyCase = anyComment, commentOnMyCase = true }, useProfileFilter = useProfile, filterCodes = sites ?? [], dailySummary = summary, caseTypes = caseTypes ?? [] },
            Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task SetProfileAsync(Person person, string[]? sites = null, string[]? caseTypes = null, string? mailLanguage = null)
    {
        var response = await person.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = sites, caseTypes, mailLanguage }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject> GroupSubscriptionAsync(Person person, Guid group) =>
        (await person.Client.GetFromJsonAsync<JsonArray>("/api/users/me/group-subscriptions", Json, Ct))!.Select(x => x!.AsObject()).Single(x => x["groupId"]!.GetValue<Guid>() == group);

    private static async Task<Guid> PublishAsync(
        Scene s, string? caseType, string? site, string title = "A case", string? subtitle = null, string? accession = null, string? description = null)
    {
        var created = await s.Publisher.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title, subtitle, accessionNo = accession, caseType, bodySiteCode = site, description }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(Json, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        var published = await s.Publisher.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync(Ct));
        return id;
    }

    // The queued mail rows stay after sending (only their model is cleared), so they can be counted whenever the sender has run.
    private Task<int> NewCaseMailCountAsync(Person person) =>
        _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == NewCaseMail.Name && m.Recipient == person.Account.Email, Ct));

    // The mail as it arrived (the sender is the real one, into the test mailbox): waits for a message with this subject (null: any).
    private async Task<MailpitMessage> MessageAsync(Person person, string? subject)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var found = (await _factory.Mailpit.MessagesToAsync(person.Account.Email, Ct)).FirstOrDefault(m => subject is null || m.Subject == subject);
            if (found is not null)
            {
                return await _factory.Mailpit.MessageAsync(found.ID, Ct);
            }

            await Task.Delay(100, Ct);
        }

        var seen = string.Join(" | ", (await _factory.Mailpit.MessagesToAsync(person.Account.Email, Ct)).Select(m => m.Subject));
        throw new Xunit.Sdk.XunitException($"No mail with the subject '{subject}' arrived for {person.Account.UserName}; there are: {seen}");
    }

    private static async Task<CommunityDto> ReadAsync(HttpClient client, Guid community) =>
        (await client.GetFromJsonAsync<CommunityDto>($"/api/communities/{community}", Json, Ct))!;

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid community, CommunityDto read, bool? caseDetails) =>
        client.PutAsJsonAsync(
            $"/api/communities/{community}",
            new
            {
                version = read.Version,
                name = read.Name,
                description = read.Description,
                slug = read.Slug,
                portalText = read.PortalText,
                acceptsRegistrations = read.AcceptsRegistrations,
                commentGraceMinutes = read.CommentGraceMinutes,
                storageProfile = read.StorageProfile,
                caseDetailsInMailSubject = caseDetails,
            },
            Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteNewCaseMailTests(SqliteApiFactory factory) : NewCaseMailTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNewCaseMailTests(PostgresApiFactory factory) : NewCaseMailTests(factory), IClassFixture<PostgresApiFactory>;
