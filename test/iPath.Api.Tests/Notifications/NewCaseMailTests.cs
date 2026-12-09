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
using iPath.Domain.Notifications;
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

    // One group; the publisher sends cases. Everybody has the profile default "e-mail me about new cases" on (MemberAsync). A: default. B: bell source off. C: daily summary. D: body-site filter that does not match (C91 against C92.0).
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

        // NOTIF3: b switched only the bell off; the e-mail channel is its own (the profile default), so b is mailed without a bell row.
        foreach (var person in new[] { a, b, f, h })
        {
            (await NewCaseMailCountAsync(person)).Should().Be(1, person.Account.UserName);
        }

        foreach (var person in new[] { s.Publisher, c, d, e, g })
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

    // An imported account that has not signed in yet (ImportedOn set, TakenOverOn empty) is neither a bell recipient nor a mail recipient; the next case after
    // the takeover mails it. The rollout protection for the thousands of imported people rests on this.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_ImportedAccountNotTakenOver_GetsNothing_UntilTheyTakeOver()
    {
        var s = await SceneAsync("nc-imp");
        var imported = await MemberAsync(s, "nc-imp-a");
        await _factory.MakeUnableToActAsync(imported.Account.Id, UnableToAct.AwaitingTakeover);

        var first = await PublishAsync(s, caseType: "biopsy", site: null);

        (await NewCaseMailCountAsync(imported)).Should().Be(0);
        (await BellRowsAsync(imported, first)).Should().BeEmpty();

        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == imported.Account.Id).TakeOver("test", _factory.Time.GetUtcNow()), Ct);
        var second = await PublishAsync(s, caseType: "biopsy", site: null);

        (await NewCaseMailCountAsync(imported)).Should().Be(1);
        (await BellRowsAsync(imported, second)).Should().Equal("CaseNew");
    }

    // The "type:" entries of a group's stored filter list are not body sites, and the body-site codes are not case types, for every reader of the list: the
    // new-case event and the comment event. X: only a case-type list that matches. Y: body site C34 plus a matching type (the site does not match). Z: only a
    // matching body site. Replacing BodySiteCodes by FilterCodes where the filter is read would fail X (and the comment row) or Z.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_TypeEntriesAreNotBodySites_AndBodySitesAreNotTypes_BothDirections()
    {
        var s = await SceneAsync("nc-prefix");
        var x = await MemberAsync(s, "nc-prefix-x");
        var y = await MemberAsync(s, "nc-prefix-y");
        var z = await MemberAsync(s, "nc-prefix-z");
        await SubscribeAsync(x, s.Group, anyComment: true, caseTypes: ["biopsy"], useProfile: false);
        await SubscribeAsync(y, s.Group, sites: ["C34"], caseTypes: ["biopsy"], useProfile: false);
        await SubscribeAsync(z, s.Group, anyComment: true, sites: ["C92"], useProfile: false);

        var caseId = await PublishAsync(s, caseType: "biopsy", site: "C92.0");

        (await NewCaseMailCountAsync(x)).Should().Be(1, "a list of only case types is no body-site filter");
        (await NewCaseMailCountAsync(y)).Should().Be(0, "its body site does not match");
        (await NewCaseMailCountAsync(z)).Should().Be(1, "a list of only body sites is no case-type filter");

        (await s.Publisher.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A comment." }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct);
        (await BellRowsAsync(x, caseId)).Should().BeEquivalentTo(["CaseNew", "CaseComment"], "the comment event reads only the body sites of the list");
        (await BellRowsAsync(z, caseId)).Should().BeEquivalentTo(["CaseNew", "CaseComment"]);
    }

    // The system switch and a paused queue: no mail row at all, the publication succeeds, the bell row stays. (No sender set up takes the same branch of
    // the code; this host always has one, so only the two switches are exercised.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_SystemSwitchOff_OrSendingPaused_NoMailRow_PublicationSucceeds_BellRowStays()
    {
        var s = await SceneAsync("nc-off");
        var a = await MemberAsync(s, "nc-off-a");
        var admin = (await _factory.SignedInClientAsync("nc-off-admin", Ct, Roles.Admin)).Client;
        try
        {
            (await ReadSettingsAsync(admin))["mailPerNewCase"]!.GetValue<bool>().Should().BeTrue("on by default");

            await SetMailPerNewCaseAsync(admin, false);
            var switchedOff = await PublishAsync(s, caseType: "biopsy", site: null);
            (await NewCaseMailCountAsync(a)).Should().Be(0);
            (await BellRowsAsync(a, switchedOff)).Should().Equal("CaseNew");

            await SetMailPerNewCaseAsync(admin, true);
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var paused = await PublishAsync(s, caseType: "biopsy", site: null);
            (await NewCaseMailCountAsync(a)).Should().Be(0, "nothing is queued for later");
            (await BellRowsAsync(a, paused)).Should().Equal("CaseNew");
        }
        finally
        {
            await admin.PostAsync("/api/admin/mail/resume", null, Ct);
            await SetMailPerNewCaseAsync(admin, true);
        }

        await PublishAsync(s, caseType: "biopsy", site: null);
        (await NewCaseMailCountAsync(a)).Should().Be(1, "back on and resumed, the next case mails");
    }

    // Whatever fails in the mail step never fails the publication: the case is published, the bell rows are written, no mail row, and the log line holds the
    // type of the exception and counts, never an address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_MailStepFails_PublicationStillSucceeds_LogHoldsNoAddress()
    {
        var s = await SceneAsync("nc-fail");
        var a = await MemberAsync(s, "nc-fail-a");
        var logsBefore = _factory.Logs.Events.Count;

        // The cap's count query (the only grouped read of the mail table on this path).
        using var fault = _factory.Faults.ArmQueryFault(
            sql => sql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase) && sql.Contains("Recipient", StringComparison.OrdinalIgnoreCase) && sql.Contains("mail", StringComparison.OrdinalIgnoreCase),
            () => new InvalidOperationException(a.Account.Email));
        var caseId = await PublishAsync(s, caseType: "biopsy", site: null);

        var state = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.State.ToString()).SingleAsync(Ct));
        state.Should().Be("Published");
        (await NewCaseMailCountAsync(a)).Should().Be(0);
        (await BellRowsAsync(a, caseId)).Should().Equal("CaseNew");
        var lines = _factory.Logs.Events.Skip(logsBefore).Where(e => e.MessageTemplate.Text.StartsWith("New-case mails for case", StringComparison.Ordinal)).Select(e => e.RenderMessage()).ToList();
        lines.Should().ContainSingle().Which.Should().Contain("InvalidOperationException").And.NotContain(a.Account.Email).And.NotContain("@");
    }

    // Deleting an account (the foreign keys cascade; the app has no other erasure) takes its subscription rows with both lists, and its profile with the default lists.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AccountDeleted_SubscriptionRowsWithTheirListsAndTheProfileGoWithIt()
    {
        var s = await SceneAsync("nc-erase");
        var a = await MemberAsync(s, "nc-erase-a");
        await SubscribeAsync(a, s.Group, sites: ["C92"], caseTypes: ["biopsy"], useProfile: false);
        await SetProfileAsync(a, caseTypes: ["cytology"], mailLanguage: "de");
        (await _factory.WithDbContextAsync(db => db.GroupSubscriptions.AsNoTracking().CountAsync(x => x.UserId == a.Account.Id, Ct))).Should().Be(1);

        await _factory.SaveAsync(
            db =>
            {
                db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.UserId == a.Account.Id));
                db.Users.Remove(db.Users.Single(u => u.Id == a.Account.Id));
            },
            Ct);

        (await _factory.WithDbContextAsync(db => db.GroupSubscriptions.AsNoTracking().CountAsync(x => x.UserId == a.Account.Id, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().CountAsync(x => x.Id == a.Account.Id, Ct))).Should().Be(0);
    }

    // NOTIF3: a fresh account has the bell as before and no e-mail at all: the bell row is written, no mail, the settings say so.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Fresh_Account_BellOnByDefault_NoMailForAnyNotificationKind()
    {
        var s = await SceneAsync("nc3-fresh");
        var a = await MemberAsync(s, "nc3-fresh-a", optIn: false);

        var profile = (await a.Client.GetFromJsonAsync<JsonObject>("/api/users/me/notification-settings", Json, Ct))!;
        profile["emailNewCases"]!.GetValue<bool>().Should().BeFalse();
        profile["emailUnreadMessages"]!.GetValue<bool>().Should().BeFalse();
        profile["emailTaskAlerts"]!.GetValue<bool>().Should().BeFalse();
        var group = await GroupSubscriptionAsync(a, s.Group);
        group["sources"]!["newCase"]!.GetValue<bool>().Should().BeTrue("the bell is on as before");
        group["sources"]!["commentOnMyCase"]!.GetValue<bool>().Should().BeTrue();
        group["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeFalse();
        group["mailUsesProfile"]!.GetValue<bool>().Should().BeTrue();
        group["dailySummary"]!.GetValue<bool>().Should().BeFalse();

        var caseId = await PublishAsync(s, caseType: "biopsy", site: "C92.0");

        (await BellRowsAsync(a, caseId)).Should().Equal("CaseNew");
        (await NewCaseMailCountAsync(a)).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.Recipient == a.Account.Email && m.TemplateName != "ConfirmAddress", Ct))).Should().Be(0, "no notification mail of any kind");
    }

    // NOTIF3: the two channels are independent, per person and group: bell on + mail off, bell off + mail on, both, none. The group's own mail choice beats the
    // profile default in both directions; a row that changed something else (the bell, a filter) leaves the e-mail to the profile default (per-channel inheritance).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_ChannelsAreIndependent_AndTheGroupChoiceBeatsTheProfileDefault_PerChannel()
    {
        var s = await SceneAsync("nc3-chan");
        // No profile default, own choices per group.
        var bellOnly = await MemberAsync(s, "nc3-bell", optIn: false);
        var mailOnly = await MemberAsync(s, "nc3-mail", optIn: false);
        var both = await MemberAsync(s, "nc3-both", optIn: false);
        var none = await MemberAsync(s, "nc3-none", optIn: false);
        await SubscribeAsync(mailOnly, s.Group, newCase: false, mail: true);
        await SubscribeAsync(both, s.Group, newCase: true, mail: true);
        await SubscribeAsync(none, s.Group, newCase: false, mail: false);
        // Profile default on: no row follows it; a row with mail false beats it; a row that only changed the bell or a filter keeps it.
        var follows = await MemberAsync(s, "nc3-follow");
        var offWins = await MemberAsync(s, "nc3-offwins");
        var bellRow = await MemberAsync(s, "nc3-bellrow");
        var filterRow = await MemberAsync(s, "nc3-filterrow");
        await SubscribeAsync(offWins, s.Group, mail: false);
        await SubscribeAsync(bellRow, s.Group, newCase: false, anyComment: true);
        await SubscribeAsync(filterRow, s.Group, sites: ["C92"], useProfile: false);
        // Profile default off, the group's own on beats it (a group row, bell as default).
        var onWins = await MemberAsync(s, "nc3-onwins", optIn: false);
        await SubscribeAsync(onWins, s.Group, mail: true);

        var caseId = await PublishAsync(s, caseType: "biopsy", site: "C92.0");

        var bell = new Dictionary<Person, bool> { [bellOnly] = true, [mailOnly] = false, [both] = true, [none] = false, [follows] = true, [offWins] = true, [bellRow] = false, [filterRow] = true, [onWins] = true };
        var mail = new Dictionary<Person, int> { [bellOnly] = 0, [mailOnly] = 1, [both] = 1, [none] = 0, [follows] = 1, [offWins] = 0, [bellRow] = 1, [filterRow] = 1, [onWins] = 1 };
        foreach (var (person, expected) in bell)
        {
            (await BellRowsAsync(person, caseId)).Should().Equal(expected ? new[] { "CaseNew" } : Array.Empty<string>(), person.Account.UserName + " bell");
            (await NewCaseMailCountAsync(person)).Should().Be(mail[person], person.Account.UserName + " mail");
        }

        // What the settings say matches: the effective mail value and whether the group follows the profile.
        var own = await GroupSubscriptionAsync(offWins, s.Group);
        own["mailUsesProfile"]!.GetValue<bool>().Should().BeFalse();
        own["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeFalse("the group's own choice beats the profile default (on)");
        var inherited = await GroupSubscriptionAsync(bellRow, s.Group);
        inherited["mailUsesProfile"]!.GetValue<bool>().Should().BeTrue();
        inherited["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeTrue("a row that only changed the bell keeps the profile default");
        inherited["sources"]!["newCase"]!.GetValue<bool>().Should().BeFalse();
        (await GroupSubscriptionAsync(onWins, s.Group))["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeTrue();
    }

    // NOTIF3: the profile default switched off again stops the mail of every group that follows it; "back to the default" (DELETE) returns a group to following it;
    // a row written before NOTIF3 (the bell bits only, no own mail choice) follows the profile default and never mails by itself.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_ProfileDefaultOffAgain_ResetFollowsIt_RowFromBeforeNotif3IsNoMailOptIn()
    {
        var s = await SceneAsync("nc3-prof");
        var a = await MemberAsync(s, "nc3-prof-a");
        var legacy = await MemberAsync(s, "nc3-prof-legacy", optIn: false);
        await SubscribeAsync(a, s.Group, mail: true);
        await _factory.SaveAsync(
            db => db.GroupSubscriptions.Add(GroupSubscription.Create(Guid.CreateVersion7(), legacy.Account.Id, s.Group)), Ct);
        await SetProfileAsync(a, emailNewCases: false);

        await PublishAsync(s, caseType: "biopsy", site: null);
        (await NewCaseMailCountAsync(a)).Should().Be(1, "the group's own choice stays on");
        (await NewCaseMailCountAsync(legacy)).Should().Be(0, "the row says nothing about mail, the profile default is off");

        (await a.Client.DeleteAsync($"/api/groups/{s.Group}/subscription", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await PublishAsync(s, caseType: "biopsy", site: null);
        (await NewCaseMailCountAsync(a)).Should().Be(1, "back to following the profile default, which is off");

        await SetProfileAsync(legacy, emailNewCases: true);
        await PublishAsync(s, caseType: "biopsy", site: null);
        (await NewCaseMailCountAsync(legacy)).Should().Be(1, "the row follows the profile default once it is on");
    }

    // NOTIF3 review S1: a PUT without mailUsesProfile (an older client's bell-only save) keeps the person's own mail choice; with the profile default on, a group
    // set to its own "off" stays off. A person without a row still follows the profile; a body without sources is the reset and follows it too.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSubscriptionPut_WithoutMailUsesProfile_KeepsTheStoredOwnMailChoice()
    {
        var s = await SceneAsync("nc3-keep");
        var offStays = await MemberAsync(s, "nc3-keep-off");
        var onStays = await MemberAsync(s, "nc3-keep-on", optIn: false);
        var noRow = await MemberAsync(s, "nc3-keep-norow");
        var reset = await MemberAsync(s, "nc3-keep-reset");
        await SubscribeAsync(offStays, s.Group, mail: false);
        await SubscribeAsync(onStays, s.Group, mail: true);
        await SubscribeAsync(reset, s.Group, mail: false);

        foreach (var person in new[] { offStays, onStays, noRow })
        {
            var old = await person.Client.PutAsJsonAsync(
                $"/api/groups/{s.Group}/subscription",
                new { sources = new { newCase = false, commentOnAnyCase = true, commentOnMyCase = true }, useProfileFilter = true, filterCodes = Array.Empty<string>(), dailySummary = false },
                Ct);
            old.StatusCode.Should().Be(HttpStatusCode.OK, await old.Content.ReadAsStringAsync(Ct));
        }

        (await reset.Client.PutAsJsonAsync($"/api/groups/{s.Group}/subscription", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var off = await GroupSubscriptionAsync(offStays, s.Group);
        off["mailUsesProfile"]!.GetValue<bool>().Should().BeFalse();
        off["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeFalse();
        off["sources"]!["newCase"]!.GetValue<bool>().Should().BeFalse("the bell change was saved");
        (await GroupSubscriptionAsync(onStays, s.Group))["sources"]!["newCaseMail"]!.GetValue<bool>().Should().BeTrue();
        (await GroupSubscriptionAsync(noRow, s.Group))["mailUsesProfile"]!.GetValue<bool>().Should().BeTrue();
        (await GroupSubscriptionAsync(reset, s.Group))["mailUsesProfile"]!.GetValue<bool>().Should().BeTrue("a body without sources is the reset");

        await PublishAsync(s, caseType: "biopsy", site: null);

        (await NewCaseMailCountAsync(offStays)).Should().Be(0, "the own off was not turned back to the profile default (on)");
        (await NewCaseMailCountAsync(onStays)).Should().Be(1);
        (await NewCaseMailCountAsync(noRow)).Should().Be(1, "no row: follows the profile default");
        (await NewCaseMailCountAsync(reset)).Should().Be(1, "the reset follows the profile default");
    }

    // NOTIF3 review S3: the daily summary counts bell rows, so it replaces the per-case mail only for a person who got the bell row. Bell off + mail on + summary on:
    // no bell row, nothing for the summary to count, so the mail is sent; bell on + mail on + summary on: the summary counts the case, no mail.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_SummaryOn_ReplacesTheMailOnlyWhenTheCaseHasABellRowToCount()
    {
        var s = await SceneAsync("nc3-sum");
        var bellOff = await MemberAsync(s, "nc3-sum-off");
        var bellOn = await MemberAsync(s, "nc3-sum-on");
        await SubscribeAsync(bellOff, s.Group, newCase: false, summary: true);
        await SubscribeAsync(bellOn, s.Group, newCase: true, summary: true);

        var caseId = await PublishAsync(s, caseType: "biopsy", site: null);

        (await BellRowsAsync(bellOff, caseId)).Should().BeEmpty();
        (await NewCaseMailCountAsync(bellOff)).Should().Be(1, "nothing for the summary to count, so the mail is sent");
        (await BellRowsAsync(bellOn, caseId)).Should().Equal("CaseNew");
        (await NewCaseMailCountAsync(bellOn)).Should().Be(0, "the summary counts this case");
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

    // NOTIF3: e-mail is opt-in, so the people of the NOTIF2 tests switch the profile default "E-mail me about new cases" on (the tests of NOTIF3 itself pass optIn: false).
    private async Task<Person> MemberAsync(Scene s, string prefix, bool optIn = true)
    {
        var person = await SignedAsync(prefix);
        await _factory.AddGroupMemberAsync(s.Group, person.Account.Id, Ct);
        if (optIn)
        {
            await SetProfileAsync(person, emailNewCases: true);
        }

        return person;
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Person(client, account);
    }

    private static async Task SubscribeAsync(
        Person person, Guid group, bool newCase = true, bool anyComment = false, bool summary = false, string[]? sites = null, string[]? caseTypes = null, bool useProfile = true, bool? mail = null)
    {
        // mail: null leaves the e-mail for new cases to the profile default; true or false is the group's own choice (it beats the profile default).
        var response = await person.Client.PutAsJsonAsync(
            $"/api/groups/{group}/subscription",
            new
            {
                sources = new { newCase, commentOnAnyCase = anyComment, commentOnMyCase = true, newCaseMail = mail == true },
                useProfileFilter = useProfile,
                filterCodes = sites ?? [],
                dailySummary = summary,
                caseTypes = caseTypes ?? [],
                mailUsesProfile = mail is null,
            },
            Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task SetProfileAsync(Person person, string[]? sites = null, string[]? caseTypes = null, string? mailLanguage = null, bool? emailNewCases = null)
    {
        var response = await person.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = sites, caseTypes, mailLanguage, emailNewCases }, Ct);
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

    private Task<List<string>> BellRowsAsync(Person person, Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == person.Account.Id && n.CaseId == caseId).Select(n => n.Kind.ToString()).ToListAsync(Ct));

    private static async Task<JsonObject> ReadSettingsAsync(HttpClient admin) => JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();

    private static async Task SetMailPerNewCaseAsync(HttpClient admin, bool on)
    {
        var current = await ReadSettingsAsync(admin);
        current["mailPerNewCase"] = on;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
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
