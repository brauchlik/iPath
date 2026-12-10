using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Application.Notifications;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// NOTIF5: an e-mail for a new comment ("any case of this group", "my case"), opt-in per group. The recipients are those of the bell row with the e-mail switch in place of the
// bell switch, plus the guards of the new-case mail; the comment's text only under the NOTIF4 switches and for a member. Break checks: mail the author, a filtered person, a
// daily-summary person with a bell row, a suspended person or a person without an address (the recipients test); mail during the grace time (the same test); send two mails to
// the owner who is both (the same test); ignore the hourly cap or paused sending (the guards test); put the case description, title or comment text where the switches forbid
// it (the privacy test).
public abstract class CommentMailTests(ApiFactory factory)
{
    private const string Marker = "NOTIF5-DISTINCTIVE-MARKER";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, TestAccount Account);

    private sealed record Scene(Guid Community, Guid Group, string GroupName, Person Owner, Person Writer);

    // O: the case's owner, "my case" and "any case" by e-mail: one mail. W: the writer, "any case" by e-mail: never told about their own comment. A: "any case" by e-mail only (no
    // bell): mailed. B: the bell only: no mail. C: e-mail and bell with the daily summary: no mail. D: e-mail with a body-site filter that does not match: no mail. E: e-mail, then
    // left the group: no mail. F: alerts suspended. G: no address. H: e-mail and summary but the bell off: mailed (the summary does not count it). Nothing during the grace time.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_MailRecipients_AreTheBellRulesWithTheMailSwitch_OneMailForOwnerWhoIsBoth_NothingDuringGraceTime()
    {
        var s = await SceneAsync("cm-recip");
        var a = await MemberAsync(s, "cm-a");
        var b = await MemberAsync(s, "cm-b");
        var c = await MemberAsync(s, "cm-c");
        var d = await MemberAsync(s, "cm-d");
        var e = await MemberAsync(s, "cm-e");
        var f = await MemberAsync(s, "cm-f");
        var g = await MemberAsync(s, "cm-g");
        var h = await MemberAsync(s, "cm-h");
        await SubscribeAsync(s.Owner, s.Group, anyMail: true, myMail: true);
        await SubscribeAsync(s.Writer, s.Group, anyMail: true);
        await SubscribeAsync(a, s.Group, anyMail: true);
        await SubscribeAsync(b, s.Group, anyComment: true);
        await SubscribeAsync(c, s.Group, anyComment: true, anyMail: true, summary: true);
        await SubscribeAsync(d, s.Group, anyMail: true, sites: ["C91"], useProfile: false);
        await SubscribeAsync(e, s.Group, anyMail: true);
        await SubscribeAsync(f, s.Group, anyMail: true);
        await SubscribeAsync(g, s.Group, anyMail: true);
        await SubscribeAsync(h, s.Group, anyMail: true, summary: true);
        await _factory.SaveAsync(db => db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == s.Group && m.UserId == e.Account.Id)), Ct);
        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == f.Account.Id).SuspendAlerts("5.1.1", _factory.Time.GetUtcNow()), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var user = db.Users.Single(u => u.Id == g.Account.Id);
                user.Email = null;
                user.NormalizedEmail = null;
            },
            Ct);
        var caseId = await PublishAsync(s, site: "C92.0");

        await CommentAsync(s.Writer, caseId, "A first comment.");
        (await CommentMailCountAsync(s.Owner)).Should().Be(0, "the comment is a draft during its grace time");
        (await _factory.PublishCommentsAsync(Ct)).Should().Be(1);

        foreach (var person in new[] { s.Owner, a, h })
        {
            (await CommentMailCountAsync(person)).Should().Be(1, person.Account.UserName);
        }

        foreach (var person in new[] { s.Writer, b, c, d, e, f })
        {
            (await CommentMailCountAsync(person)).Should().Be(0, person.Account.UserName);
        }

        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == NewCommentMail.Name && m.Recipient == g.Account.Email, Ct))).Should().Be(0);
        (await BellRowsAsync(b, caseId)).Should().Equal("CaseComment");
        (await BellRowsAsync(a, caseId)).Should().BeEmpty("A switched only the e-mail on");
        (await BellRowsAsync(c, caseId)).Should().Equal("CaseComment");
        var forOwner = await MessageAsync(s.Owner, x => x.StartsWith("New comment:", StringComparison.Ordinal));
        forOwner.Subject.Should().Be("New comment: A case · Sample site two, part zero (C92.0) · Biopsy");
        forOwner.Text.Should().StartWith(s.Writer.Account.UserName + " commented on a case in the group " + s.GroupName);

        // A blind case tells nobody, by e-mail neither.
        var blind = await PublishAsync(s, site: "C92.0");
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(x => x.Id == blind)).Property(x => x.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        await CommentAsync(s.Writer, blind, "Blind.");
        await _factory.PublishCommentsAsync(Ct);
        (await CommentMailCountAsync(s.Owner)).Should().Be(1);
        (await CommentMailCountAsync(a)).Should().Be(1);

        // "My case" alone: the owner of a case is mailed for a comment there even without "any case" (and unfiltered).
        await SubscribeAsync(s.Owner, s.Group, myMail: true, sites: ["C91"], useProfile: false);
        await CommentAsync(s.Writer, caseId, "A second comment.");
        await _factory.PublishCommentsAsync(Ct);
        (await CommentMailCountAsync(s.Owner)).Should().Be(2);
    }

    // The guards of the new-case mail: the hourly cap (counted for comment mails on their own), paused sending (no row, nothing queued for later); the rollout switch "Mail per
    // new case" does not cover comments.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_HourlyCap_PausedSending_NoMailRow_MailPerNewCaseDoesNotApply()
    {
        var s = await SceneAsync("cm-guard");
        var a = await MemberAsync(s, "cm-guard-a");
        await SubscribeAsync(a, s.Group, anyMail: true);
        var caseId = await PublishAsync(s, site: null);
        var admin = (await _factory.SignedInClientAsync("cm-guard-admin", Ct, Roles.Admin)).Client;
        try
        {
            await SetMailPerNewCaseAsync(admin, false);
            await CommentAsync(s.Writer, caseId, "One.");
            await _factory.PublishCommentsAsync(Ct);
            (await CommentMailCountAsync(a)).Should().Be(1, "the new-case switch does not cover comment mails");

            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            await CommentAsync(s.Writer, caseId, "Two.");
            await _factory.PublishCommentsAsync(Ct);
            (await CommentMailCountAsync(a)).Should().Be(1, "nothing is queued while sending is paused");
        }
        finally
        {
            await admin.PostAsync("/api/admin/mail/resume", null, Ct);
            await SetMailPerNewCaseAsync(admin, true);
        }

        await _factory.SaveAsync(
            db =>
            {
                for (var i = 0; i < CommentMailer.PerRecipientPerHour - 1; i++)
                {
                    db.MailMessages.Add(MailMessage.Queue(Guid.CreateVersion7(), NewCommentMail.Name, "en", a.Account.Email, "{}", _factory.Time.GetUtcNow()).Value);
                }
            },
            Ct);
        await CommentAsync(s.Writer, caseId, "Three.");
        await _factory.PublishCommentsAsync(Ct);
        (await CommentMailCountAsync(a)).Should().Be(CommentMailer.PerRecipientPerHour, "the comment over the cap added no mail");
        (await BellRowsAsync(a, caseId)).Should().BeEmpty();
    }

    // The privacy matrix. The case's title, subtitle, accession number and description and the comment's text hold distinctive strings.
    // 1. Community: title and content off. No mail holds any of them (only the commenter's name and the link).
    // 2. Content allowed, the person's switch off: no comment text. 3. Both on: the comment's text, escaped in the HTML, cut at 1,500 characters; never the description.
    // 4. A recipient who is not a member (fed to the mailer directly): no text and no name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_Content_OnlyUnderTheSwitches_ForAMember_NeverTheDescription()
    {
        var s = await SceneAsync("cm-priv");
        var on = await MemberAsync(s, "cm-priv-on");
        var off = await MemberAsync(s, "cm-priv-off");
        await SubscribeAsync(on, s.Group, anyMail: true);
        await SubscribeAsync(off, s.Group, anyMail: true, content: false);
        await SetCommunityAsync(s, title: false, content: false);
        var caseId = await PublishAsync(s, site: "C92.0", title: Marker + "-TITLE", subtitle: Marker + "-SUB", accession: Marker + "-ACC", description: Marker + "-DESC");
        var text = Marker + "-COMMENT <script>alert(1)</script> & \"x\"\nsecond line " + string.Concat(Enumerable.Repeat("word ", 400));

        await CommentAsync(s.Writer, caseId, text);
        await _factory.PublishCommentsAsync(Ct);
        foreach (var person in new[] { on, off })
        {
            var message = await MessageAsync(person, _ => true);
            (message.Subject + message.Text + message.HTML).Should().NotContain(Marker);
            message.Subject.Should().Be("New comment: Sample site two, part zero (C92.0) · Biopsy");
            message.Text.Should().Contain(s.Writer.Account.UserName);
        }

        await SetCommunityAsync(s, content: true);
        await ClearMailboxAsync(on, off);
        await CommentAsync(s.Writer, caseId, text);
        await _factory.PublishCommentsAsync(Ct);
        var forOff = await MessageAsync(off, _ => true);
        (forOff.Subject + forOff.Text + forOff.HTML).Should().NotContain(Marker, "the person switched the text off");
        var forOn = await MessageAsync(on, _ => true);
        (forOn.Subject + forOn.Text + forOn.HTML).Should().NotContain(Marker + "-DESC").And.NotContain(Marker + "-TITLE").And.NotContain(Marker + "-SUB").And.NotContain(Marker + "-ACC");
        forOn.Text.Should().Contain(Marker + "-COMMENT <script>alert(1)</script> & \"x\"").And.Contain("second line word").And.Contain("word…");
        forOn.HTML.Should().Contain(Marker + "-COMMENT &lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;x&quot;").And.NotContain("<script");
        forOn.Text.Length.Should().BeLessThan(text.Length, "the text is cut");

        // A recipient who may not see the case: the mailer gets them directly (the public path never offers one).
        var outsider = await SignedAsync("cm-priv-o");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
            var mailer = scope.ServiceProvider.GetRequiredService<CommentMailer>();
            var found = await db.Cases.SingleAsync(x => x.Id == caseId, Ct);
            var comment = await db.Comments.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.PostedOn).FirstAsync(Ct);
            var settings = await RecipientSettings.LoadAsync(db, s.Group, [outsider.Account.Id], Ct);
            settings.WantsCaseContent(outsider.Account.Id).Should().BeTrue("only the visibility rule keeps the text out");
            await mailer.QueueAsync(db, users, settings, found, comment, [outsider.Account.Id], new HashSet<Guid>(), false, _factory.Time.GetUtcNow(), Ct);
            await db.SaveChangesAsync(Ct);
        }

        var forOutsider = await MessageAsync(outsider, _ => true);
        (forOutsider.Text + forOutsider.HTML).Should().NotContain(Marker).And.NotContain(s.Writer.Account.UserName);
        forOutsider.Text.Should().StartWith("A colleague commented");
    }

    // The settings: both off by default and on a row from before NOTIF5; the PUT stores them, a save that leaves them out keeps them, a bare body (the reset) clears them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_CommentMail_OffByDefault_RoundTrip_OmittedKeeps_OldRowReadsOff()
    {
        var s = await SceneAsync("cm-set");
        var a = await MemberAsync(s, "cm-set-a");

        var fresh = await GroupSubscriptionAsync(a, s.Group);
        fresh["sources"]!["commentOnAnyCaseMail"]!.GetValue<bool>().Should().BeFalse();
        fresh["sources"]!["commentOnMyCaseMail"]!.GetValue<bool>().Should().BeFalse();

        await SubscribeAsync(a, s.Group, anyMail: true, myMail: false);
        var saved = await GroupSubscriptionAsync(a, s.Group);
        saved["sources"]!["commentOnAnyCaseMail"]!.GetValue<bool>().Should().BeTrue();
        saved["sources"]!["commentOnMyCaseMail"]!.GetValue<bool>().Should().BeFalse();
        saved["isDefault"]!.GetValue<bool>().Should().BeFalse();

        var bellOnly = await a.Client.PutAsJsonAsync(
            $"/api/groups/{s.Group}/subscription",
            new { sources = new { newCase = false, commentOnAnyCase = true, commentOnMyCase = true }, useProfileFilter = true, filterCodes = Array.Empty<string>(), dailySummary = false },
            Ct);
        bellOnly.StatusCode.Should().Be(HttpStatusCode.OK, await bellOnly.Content.ReadAsStringAsync(Ct));
        var kept = await GroupSubscriptionAsync(a, s.Group);
        kept["sources"]!["newCase"]!.GetValue<bool>().Should().BeFalse();
        kept["sources"]!["commentOnAnyCaseMail"]!.GetValue<bool>().Should().BeTrue("the omitted field keeps the stored choice");

        await SubscribeAsync(a, s.Group, anyMail: false, myMail: true);
        var swapped = await GroupSubscriptionAsync(a, s.Group);
        swapped["sources"]!["commentOnAnyCaseMail"]!.GetValue<bool>().Should().BeFalse();
        swapped["sources"]!["commentOnMyCaseMail"]!.GetValue<bool>().Should().BeTrue();

        (await a.Client.PutAsJsonAsync($"/api/groups/{s.Group}/subscription", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var reset = await GroupSubscriptionAsync(a, s.Group);
        reset["sources"]!["commentOnMyCaseMail"]!.GetValue<bool>().Should().BeFalse("a body without sources is the reset");
        reset["isDefault"]!.GetValue<bool>().Should().BeTrue();

        // A row as written before NOTIF5 (the bell bits only, and a lone choice bit without its marker): off.
        var b = await MemberAsync(s, "cm-set-b");
        await SubscribeAsync(b, s.Group, anyComment: true);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.GroupSubscriptions.Single(x => x.UserId == b.Account.Id && x.GroupId == s.Group);
                row.Apply(NotificationSources.NewCase | NotificationSources.CommentOnAnyCase | NotificationSources.CommentOnMyCaseMail, true, [], [], false, _factory.Time.GetUtcNow());
            },
            Ct);
        var old = await GroupSubscriptionAsync(b, s.Group);
        old["sources"]!["commentOnAnyCaseMail"]!.GetValue<bool>().Should().BeFalse();
        old["sources"]!["commentOnMyCaseMail"]!.GetValue<bool>().Should().BeFalse();
    }

    // ---- helpers ----

    private static readonly System.Text.Json.JsonSerializerOptions Json = D1Scene.JsonOptions;

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "NOTIF5 " + prefix);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var owner = await SignedAsync(prefix + "-own");
        var writer = await SignedAsync(prefix + "-wri");
        await _factory.AddGroupMemberAsync(group.Id, owner.Account.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, writer.Account.Id, Ct);
        var name = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == group.Id).Select(g => g.Name).SingleAsync(Ct));
        return new Scene(community.Id, group.Id, name, owner, writer);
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
        Person person, Guid group, bool anyComment = false, bool myComment = false, bool anyMail = false, bool myMail = false, bool summary = false, string[]? sites = null, bool useProfile = true, bool? content = null)
    {
        var response = await person.Client.PutAsJsonAsync(
            $"/api/groups/{group}/subscription",
            new
            {
                sources = new { newCase = false, commentOnAnyCase = anyComment, commentOnMyCase = myComment, newCaseMail = false, newCaseContent = content != false, commentOnAnyCaseMail = anyMail, commentOnMyCaseMail = myMail },
                useProfileFilter = useProfile,
                filterCodes = sites ?? [],
                dailySummary = summary,
                caseTypes = Array.Empty<string>(),
                mailUsesProfile = true,
                contentUsesProfile = content is null,
            },
            Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject> GroupSubscriptionAsync(Person person, Guid group) =>
        (await person.Client.GetFromJsonAsync<JsonArray>("/api/users/me/group-subscriptions", Json, Ct))!.Select(x => x!.AsObject()).Single(x => x["groupId"]!.GetValue<Guid>() == group);

    private static async Task<Guid> PublishAsync(Scene s, string? site, string title = "A case", string? subtitle = null, string? accession = null, string? description = null)
    {
        var created = await s.Owner.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title, subtitle, accessionNo = accession, caseType = "biopsy", bodySiteCode = site, description }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(Json, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        var published = await s.Owner.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync(Ct));
        return id;
    }

    private static async Task CommentAsync(Person person, Guid caseId, string text)
    {
        var response = await person.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<int> CommentMailCountAsync(Person person) =>
        _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == NewCommentMail.Name && m.Recipient == person.Account.Email, Ct));

    private Task<List<string>> BellRowsAsync(Person person, Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == person.Account.Id && n.CaseId == caseId).Select(n => n.Kind.ToString()).ToListAsync(Ct));

    private readonly Dictionary<string, HashSet<string>> _seen = [];

    // The next mail for this person that was not read before (the mailbox is shared by the whole class): waits for it.
    private async Task<MailpitMessage> MessageAsync(Person person, Func<string, bool> matches)
    {
        var seen = _seen.TryGetValue(person.Account.Email, out var known) ? known : _seen[person.Account.Email] = [];
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var found = (await _factory.Mailpit.MessagesToAsync(person.Account.Email, Ct)).FirstOrDefault(m => !seen.Contains(m.ID) && matches(m.Subject));
            if (found is not null)
            {
                seen.Add(found.ID);
                return await _factory.Mailpit.MessageAsync(found.ID, Ct);
            }

            await Task.Delay(100, Ct);
        }

        throw new Xunit.Sdk.XunitException($"No new mail arrived for {person.Account.UserName}");
    }

    // Marks every mail that arrived so far as read, so MessageAsync waits for the next one.
    private async Task ClearMailboxAsync(params Person[] people)
    {
        foreach (var person in people)
        {
            var seen = _seen.TryGetValue(person.Account.Email, out var known) ? known : _seen[person.Account.Email] = [];
            foreach (var message in await _factory.Mailpit.MessagesToAsync(person.Account.Email, Ct))
            {
                seen.Add(message.ID);
            }
        }
    }

    private static async Task SetMailPerNewCaseAsync(HttpClient admin, bool on)
    {
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["mailPerNewCase"] = on;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task SetCommunityAsync(Scene s, bool? title = null, bool? content = null) =>
        await _factory.SaveAsync(
            db =>
            {
                var community = db.Communities.Single(x => x.Id == s.Community);
                var now = _factory.Time.GetUtcNow();
                if (title is { } t)
                {
                    community.SetCaseTitleInMailSubject(t, now);
                }

                if (content is { } c)
                {
                    community.SetCaseContentInMails(c, now);
                }
            },
            Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentMailTests(SqliteApiFactory factory) : CommentMailTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentMailTests(PostgresApiFactory factory) : CommentMailTests(factory), IClassFixture<PostgresApiFactory>;
