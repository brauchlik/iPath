using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Application.Notifications;
using iPath.Application.TaskAssignments;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using iPath.Infrastructure.TaskAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.TaskAssignments;

// TASKMAIL1, the TASKMAIL1 brief (project archive): "Email me about tasks" (a profile switch, default off). One mail per task bell row of a person who switched it on,
// written with the row; the content names the event, the group and its community (and a proposal's deadline) and links the case, nothing else. The
// recipient rules are TASK1's and are not tested again here; the NOTIF1 gates are (cannot act, alerts suspended, no address, mail paused).
// Break checks: queue the mail for a person with the switch off (the switch test); put the case title, a person or the reason in the model (the content
// test); mail the actor (the gates test); skip the pause gate (the gates test).
public abstract class TaskMailTests(ApiFactory factory) : IAsyncDisposable
{
    private const string TitleMarker = "TASKMAIL-TITLE-MARKER";
    private const string ReasonMarker = "TASKMAIL-REASON-MARKER";
    private const string GroupName = "Tasks <i>& co</i>";

    // Markup, quotes, a line break and 100 characters, the column's limit (written straight to the table; the names are only encoded, never trusted).
    private static readonly string CommunityName = "<script>alert(\"x\")</script> 'Q' & \"R\"\nsecond line " + new string('c', 49);

    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    // The subject of each kind (the template's plain words), "in iPath" after it.
    private static readonly Dictionary<NotificationKind, string> Phrases = new()
    {
        [NotificationKind.TaskProposed] = "A task was proposed to you",
        [NotificationKind.TaskAssigned] = "A task was assigned to you",
        [NotificationKind.TaskDeclined] = "A task was declined",
        [NotificationKind.TaskReturned] = "A task was returned",
        [NotificationKind.TaskExpired] = "A task expired",
        [NotificationKind.TaskCompleted] = "A task was completed",
        [NotificationKind.TaskCancelled] = "A task was cancelled",
        [NotificationKind.TaskUnassigned] = "A case has nobody for its task",
    };

    private readonly ApiFactory _factory = Initialize(factory);

    private readonly List<Guid> _groups = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id, string UserName, string Email);

    private sealed record Scene(Guid Group, Guid Community, string CommunityName, Person Owner, Person Moderator);

    // The class shares one database and one fake clock: a task left open would be expired by a later job run; each test closes what it left.
    public async ValueTask DisposeAsync()
    {
        foreach (var group in _groups)
        {
            await _factory.WithDbContextAsync(db => db.TaskAssignments
                .Where(t => (t.State == TaskState.Proposed || t.State == TaskState.Accepted) && db.Cases.Any(c => c.Id == t.CaseId && c.GroupId == group))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.State, TaskState.Cancelled), CancellationToken.None));
        }

        GC.SuppressFinalize(this);
    }

    // Every task event kind through the API and the job, for people with the switch on: one mail per bell row (the mails are the rows, kind by kind),
    // the content rules, the encoded names, the deadline of a proposal only, the mail log type.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SwitchedOn_OneMailPerBellRow_EveryKind_ContentHasNoCaseDataAndNoPeople()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign);
        var consultant = await ConsultantAsync(s.Group, "cons");
        foreach (var person in new[] { s.Owner, s.Moderator, consultant })
        {
            await SetSwitchAsync(person, true);

            // NOTIF2: a new case is also mailed to the group's people; this test counts the task mails only.
            (await person.Client.PutAsJsonAsync($"/api/groups/{s.Group}/subscription", new { sources = new { newCase = false, commentOnAnyCase = false, commentOnMyCase = true }, useProfileFilter = true, filterCodes = Array.Empty<string>(), dailySummary = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var before = _factory.Time.GetUtcNow();

        // Proposed (the server proposes at publication), then a decline with a reason: Declined to the moderator, nobody left: Unassigned.
        var case1 = await PublishAsync(s.Owner, s.Group, TitleMarker + " one", "C34.1");
        var proposed = (await TasksOfAsync(case1)).Single();
        (await ActAsync(consultant, proposed.Id, "decline", ReasonMarker)).Should().Be(HttpStatusCode.OK);

        // Assigned (a moderator's direct assignment), then Returned to the moderator who assigned it.
        var case2 = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct, title: TitleMarker + " two")).Id;
        var assigned = await StartAsync(s.Moderator, case2, consultant, direct: true);
        (await ActAsync(consultant, assigned, "return", ReasonMarker)).Should().Be(HttpStatusCode.OK);

        // Cancelled: a moderator cancels a proposal to the consultant (the auto proposal of a published case).
        var case3 = await PublishAsync(s.Owner, s.Group, TitleMarker + " three", null);
        (await ActAsync(s.Moderator, (await TasksOfAsync(case3)).Single().Id, "cancel", ReasonMarker)).Should().Be(HttpStatusCode.OK);

        // Completed: the consultant accepts and completes an auto proposal; the owner (review of their case) is told.
        var case4 = await PublishAsync(s.Owner, s.Group, TitleMarker + " four", null);
        var four = (await TasksOfAsync(case4)).Single().Id;
        (await ActAsync(consultant, four, "accept")).Should().Be(HttpStatusCode.OK);
        (await ActAsync(consultant, four, "complete")).Should().Be(HttpStatusCode.OK);

        // Expired: the job lets a proposal lapse (Expired, then Unassigned: nobody left).
        var case5 = await PublishAsync(s.Owner, s.Group, TitleMarker + " five", null);
        // The mail worker takes its leases from the fake clock: a mail still being sent when the clock jumps 30 hours looks abandoned and is sent a
        // second time (a test artefact, see the report). So every mail queued so far is sent first.
        await WaitUntilSentAsync();
        _factory.Time.Advance(TimeSpan.FromHours(30));
        (await _factory.Services.GetRequiredService<TaskTimeoutJob>().RunOnceAsync(Ct)).Should().Be(1);

        var rows = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.Kind != NotificationKind.Message && n.Kind != NotificationKind.CaseNew && n.Kind != NotificationKind.CaseComment && db.Cases.Any(c => c.Id == n.CaseId && c.GroupId == s.Group)).ToListAsync(Ct));
        rows.Select(r => r.Kind).Distinct().Should().BeEquivalentTo(
            [NotificationKind.TaskProposed, NotificationKind.TaskAssigned, NotificationKind.TaskDeclined, NotificationKind.TaskReturned, NotificationKind.TaskExpired,
             NotificationKind.TaskCompleted, NotificationKind.TaskCancelled, NotificationKind.TaskUnassigned], "the walk reaches every kind");
        var emails = new[] { s.Owner.Email, s.Moderator.Email, consultant.Email };
        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == TaskEventMail.Name && emails.Contains(m.Recipient), Ct)))
            .Should().Be(rows.Count, "one mail per bell row");

        // The sender's model is erased once a mail is sent, so the content is read from what arrived. For every person the kinds of the mails are the
        // kinds of their rows (one mail per row, nothing else).
        var names = new[] { s.Owner.UserName, s.Moderator.UserName, consultant.UserName };
        var seen = new List<string>();
        foreach (var person in new[] { s.Owner, s.Moderator, consultant })
        {
            var expected = rows.Count(r => r.OwnerId == person.Id);
            var delivered = await WaitForDeliveryAsync(person.Email, expected);
            delivered.Should().Be(expected, person.UserName + ": " + string.Join(" | ", (await _factory.Mailpit.MessagesToAsync(person.Email, Ct)).Select(m => m.Subject)));
            var arrived = new List<string>();
            foreach (var summary in await _factory.Mailpit.MessagesToAsync(person.Email, Ct))
            {
                var message = await _factory.Mailpit.MessageAsync(summary.ID, Ct);
                var all = message.Subject + message.HTML + message.Text;
                var kind = Phrases.Single(p => message.Subject == p.Value + " in iPath").Key;
                arrived.Add(kind.ToString());
                all.Should().NotContain(TitleMarker).And.NotContain(ReasonMarker).And.NotContain("C34");
                foreach (var other in names.Where(n => n != person.UserName))
                {
                    all.Should().NotContain(other, "no name of another person");
                }

                message.HTML.Should().Contain("Tasks &lt;i&gt;&amp; co&lt;/i&gt;").And.NotContain("<i>& co</i>").And.NotContain("<script>").And.Contain("&lt;script&gt;")
                    .And.Contain($"{ApiFactory.PublicBaseUrl}cases/");
                message.Subject.Should().NotContain("script");
                Flat(message.Text).Should().Contain(Flat($"Group: {GroupName} ({s.CommunityName})")).And.Contain($"{ApiFactory.PublicBaseUrl}cases/");
                if (kind == NotificationKind.TaskProposed)
                {
                    var deadline = TimeZoneInfo.ConvertTime(before.AddHours(24), _factory.Time.LocalTimeZone);
                    message.Text.Should().Contain("Please answer by " + deadline.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " (UTC");
                }
                else
                {
                    message.Text.Should().NotContain("Please answer by");
                }
            }

            arrived.Order().Should().Equal(rows.Where(r => r.OwnerId == person.Id).Select(r => r.Kind.ToString()).Order(), person.UserName);
            seen.AddRange(arrived);
        }

        seen.Distinct().Should().HaveCount(8, "every kind arrived");
        var admin = await AdminAsync();
        var log = (await (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { search = consultant.Email }, Ct)).Content.ReadFromJsonAsync<PagedResult<MailLogRow>>(JsonOptions, Ct))!;
        log.Items.Should().Contain(r => r.Type == "Notification");
        _ = (case1, case5);
    }

    // The switch: off by default (no mail, the bell row stays); the PUT keeps the body-site list and the list's PUT keeps the switch; a switch-off stops the mail.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_DefaultOff_SavedWithTheOwnSettings_OffAgainStopsTheMail()
    {
        var s = await SceneAsync(AssignmentStrategy.Moderated);
        var consultant = await ConsultantAsync(s.Group, "cons");
        (await SettingsAsync(consultant)).Should().BeEquivalentTo(new { EmailTaskAlerts = false });

        var firstCase = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        await StartAsync(s.Moderator, firstCase, consultant, direct: false);
        (await RowsOfAsync(consultant)).Should().ContainSingle("the bell row is written");
        (await MailsToAsync(consultant)).Should().BeEmpty("the switch is off by default");

        (await consultant.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = new[] { "C34" } }, Ct)).EnsureSuccessStatusCode();
        var before = await SettingsAsync(consultant);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var on = await PutSettingsAsync(consultant, new { emailTaskAlerts = true });
        on.Should().BeEquivalentTo(new { EmailTaskAlerts = true, BodySiteCodes = new[] { "C34" } }, "a PUT without the list leaves the list");
        on.ProfileVersion.Should().NotBe(before.ProfileVersion, "the save moves the profile's version token");
        (await PutSettingsAsync(consultant, new { bodySiteCodes = new[] { "C18" } })).Should().BeEquivalentTo(new { EmailTaskAlerts = true, BodySiteCodes = new[] { "C18" } });
        (await SettingsAsync(consultant)).EmailTaskAlerts.Should().BeTrue();

        var secondCase = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        await StartAsync(s.Moderator, secondCase, consultant, direct: false);
        (await MailsToAsync(consultant)).Should().ContainSingle("only the event after the switch");

        (await PutSettingsAsync(consultant, new { emailTaskAlerts = false })).EmailTaskAlerts.Should().BeFalse();
        var thirdCase = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        await StartAsync(s.Moderator, thirdCase, consultant, direct: false);
        (await RowsOfAsync(consultant)).Should().HaveCount(3);
        (await MailsToAsync(consultant)).Should().ContainSingle();
    }

    // The NOTIF1 gates and the actor: a person who cannot act, with alerts suspended, with no address, while sending is paused: the row, no mail. The actor
    // (a moderator with the switch on) is never mailed. A control with everything right gets the mail, so none of the rows is empty for another reason.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Gates_CannotAct_AlertsSuspended_NoAddress_MailPaused_ActorNever_GetNoMail()
    {
        var s = await SceneAsync(AssignmentStrategy.Moderated);
        var control = await ConsultantAsync(s.Group, "ctl");
        var locked = await ConsultantAsync(s.Group, "lock");
        var suspended = await ConsultantAsync(s.Group, "susp");
        var noAddress = await ConsultantAsync(s.Group, "noaddr");
        var paused = await ConsultantAsync(s.Group, "pause");
        foreach (var person in new[] { s.Moderator, control, locked, suspended, noAddress, paused })
        {
            await SetSwitchAsync(person, true);
        }

        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);
        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == suspended.Id).SuspendAlerts("5.1.1", _factory.Time.GetUtcNow()), Ct);
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.Id == noAddress.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Email, (string?)null), Ct));

        foreach (var person in new[] { control, locked, suspended, noAddress })
        {
            var @case = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
            await StartAsync(s.Moderator, @case, person, direct: false);
        }

        var admin = await AdminAsync();
        (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        try
        {
            var pausedCase = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
            await StartAsync(s.Moderator, pausedCase, paused, direct: false);
        }
        finally
        {
            (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await MailsToAsync(control)).Should().ContainSingle("the control gets its mail");
        (await MailsToAsync(suspended)).Should().BeEmpty();
        (await RowsOfAsync(suspended)).Should().ContainSingle("the bell row stays");
        (await RowsOfAsync(noAddress)).Should().ContainSingle("the bell row stays");
        (await RowsOfAsync(paused)).Should().ContainSingle("the bell row stays while sending is paused");
        (await MailsToAsync(paused)).Should().BeEmpty("nothing is queued while sending is paused");
        (await MailsToAsync(locked)).Should().BeEmpty();
        (await RowsOfAsync(locked)).Should().BeEmpty("a person who cannot act has no row (TASK1)");
        (await MailsToAsync(s.Moderator)).Should().BeEmpty("the actor is never mailed");
        (await RowsOfAsync(s.Moderator)).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == TaskEventMail.Name && m.Recipient == null, Ct))).Should().Be(0);
    }

    // No sender is set up at all (the summary's MaySend: a transport exists): the bell row stays, no mail is queued, so nothing stale goes out when a server is
    // configured later. The control, with a sender, queues its mail. The mailer is built by hand with the one port replaced.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NoSenderSetUp_RowStays_NoMailQueued_WithASenderTheMailIsQueued()
    {
        var s = await SceneAsync(AssignmentStrategy.Moderated);
        var consultant = await ConsultantAsync(s.Group, "nosender");
        await SetSwitchAsync(consultant, true);
        var caseId = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;

        async Task WriteAsync(MailSource source)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
            var mailer = new TaskMailer(sp.GetRequiredService<IMailQueue>(), new FixedSource(source), sp.GetRequiredService<AccountSettings>(), _factory.Time);
            var now = _factory.Time.GetUtcNow();
            await mailer.WriteAsync(db, sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>(), s.Group,
                [Notification.TaskEvent(Guid.CreateVersion7(now), NotificationKind.TaskProposed, consultant.Id, null, caseId, now)], null, Ct);
            await db.SaveChangesAsync(Ct);
        }

        await WriteAsync(MailSource.None);
        (await RowsOfAsync(consultant)).Should().ContainSingle("the bell row is written");
        (await MailsToAsync(consultant)).Should().BeEmpty("no sender, no mail");

        await WriteAsync(MailSource.Configuration);
        (await RowsOfAsync(consultant)).Should().HaveCount(2);
        (await MailsToAsync(consultant)).Should().ContainSingle();
    }

    private sealed class FixedSource(MailSource source) : IMailConfiguration
    {
        public Task<MailSource> SourceAsync(CancellationToken ct) => Task.FromResult(source);

        public bool ConfigurationIsSet => source == MailSource.Configuration;

        public MailEffective Describe(SystemSettings? row) => MailEffective.NotConfigured with { Source = source };
    }

    // ---- helpers ----

    private async Task<Scene> SceneAsync(AssignmentStrategy strategy)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "TASKMAIL1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        _groups.Add(group.Id);
        await _factory.SaveAsync(db =>
        {
            var entity = db.Groups.Single(g => g.Id == group.Id);
            db.Entry(entity).Property(g => g.Name).CurrentValue = GroupName;
            entity.SetTaskSettings(strategy, 24, 3, _factory.Time.GetUtcNow());
        }, Ct);
        var owner = await MemberAsync(group.Id, "owner");
        var moderator = await SignedAsync("mod");
        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Communities.Single(c => c.Id == community.Id)).Property(c => c.Name).CurrentValue = CommunityName, Ct);
        return new Scene(group.Id, community.Id, CommunityName, owner, moderator);
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync("tm1-" + prefix, Ct);
        return new Person(client, account.Id, account.UserName, account.Email);
    }

    private async Task<Person> MemberAsync(Guid group, string prefix)
    {
        var person = await SignedAsync(prefix);
        await _factory.AddGroupMemberAsync(group, person.Id, Ct);
        return person;
    }

    private async Task<Person> ConsultantAsync(Guid group, string prefix)
    {
        var person = await MemberAsync(group, prefix);
        await K1Scene.SetConsultantRowAsync(_factory, group, person.Id, Ct);
        await _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == person.Id);
            profile.Update(profile.ToValues() with { IsConsultant = true });
        }, Ct);
        return person;
    }

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("tm1-admin", Ct, Roles.Admin)).Client;

    private static Task SetSwitchAsync(Person person, bool on) => PutSettingsAsync(person, new { emailTaskAlerts = on });

    private static async Task<NotificationSettingsDto> PutSettingsAsync(Person person, object body)
    {
        var response = await person.Client.PutAsJsonAsync("/api/users/me/notification-settings", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<NotificationSettingsDto>(JsonOptions, Ct))!;
    }

    private static async Task<NotificationSettingsDto> SettingsAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<NotificationSettingsDto>("/api/users/me/notification-settings", JsonOptions, Ct))!;

    private async Task<Guid> PublishAsync(Person person, Guid group, string title, string? site)
    {
        var created = await person.Client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title, bodySiteCode = site }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        var publish = await person.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        return id;
    }

    private async Task<Guid> StartAsync(Person caller, Guid caseId, Person assignee, bool direct)
    {
        var response = await caller.Client.PostAsJsonAsync($"/api/cases/{caseId}/tasks", new { type = "DiagnosticReview", assigneeId = assignee.Id, direct }, Ct);
        return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!["id"]!.GetValue<Guid>() : Guid.Empty;
    }

    private static async Task<HttpStatusCode> ActAsync(Person caller, Guid taskId, string action, string? reason = null) =>
        (await caller.Client.PostAsJsonAsync($"/api/tasks/{taskId}/{action}", new { reason }, Ct)).StatusCode;

    private Task<List<TaskAssignment>> TasksOfAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().Where(t => t.CaseId == caseId).OrderBy(t => t.CreatedOn).ThenBy(t => t.Id).ToListAsync(Ct));

    private Task<List<Notification>> RowsOfAsync(Person person) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == person.Id && n.Kind != NotificationKind.Message && n.Kind != NotificationKind.CaseNew && n.Kind != NotificationKind.CaseComment).ToListAsync(Ct));

    private async Task<List<MailMessage>> MailsToAsync(Person person) =>
        (await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().Where(m => m.TemplateName == TaskEventMail.Name && m.Recipient == person.Email).ToListAsync(Ct)));

    // Mail transport may fold long lines; compare with every run of white space as one space.
    private static string Flat(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    private async Task WaitUntilSentAsync()
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        while (TimeProvider.System.GetUtcNow() < deadline
            && await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().AnyAsync(m => m.Status == JobStatus.Queued || m.Status == JobStatus.Processing, Ct)))
        {
            await Task.Delay(100, Ct);
        }
    }

    private async Task<int> WaitForDeliveryAsync(string address, int expected)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var arrived = (await _factory.Mailpit.MessagesToAsync(address, Ct)).Count;
            if (arrived >= expected)
            {
                return arrived;
            }

            await Task.Delay(100, Ct);
        }

        return (await _factory.Mailpit.MessagesToAsync(address, Ct)).Count;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteTaskMailTests(SqliteApiFactory factory) : TaskMailTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresTaskMailTests(PostgresApiFactory factory) : TaskMailTests(factory), IClassFixture<PostgresApiFactory>;
