using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// NOTIF1, rules D1 to D5 of the NOTIF1 report (project archive): the daily summary mail. Break checks: count a group whose window is younger than the gap (the
// "younger than the gap" test); do not move the counting starts after sending (the "second run" test); put a title or a body site in the model
// (the marker test); mail a person who left the group (the "ignored" row).
public abstract class NotificationSummaryTests(ApiFactory factory)
{
    private const string TitleMarker = "SUMMARY-TITLE-MARKER";
    private const string TextMarker = "SUMMARY-COMMENT-MARKER";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, TestAccount Account);

    private async Task RunSummaryAsync()
    {
        var summary = _factory.Services.GetServices<IDailyCleanup>().Single(c => c.Name == "NotificationSummary");
        await using var scope = _factory.Services.CreateAsyncScope();
        await summary.RunAsync(scope.ServiceProvider, Ct);
    }

    // D1, D2, D5: one mail for two groups, the counts, the group and community names and the links; no case title, person name, text or body site; logged as "Notification".
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Summary_TwoGroupsWithNewEvents_OneMailWithCountsGroupNamesAndLinks()
    {
        var (groupA, groupB, sender, member) = await TwoGroupsAsync("sum-ok");
        const string markupName = "Tumours <i>& more</i>";
        await _factory.SaveAsync(db => db.Entry(db.Groups.Single(g => g.Id == groupA)).Property(g => g.Name).CurrentValue = markupName, Ct);
        var names = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == groupA || g.Id == groupB)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { g.Id, GroupName = g.Name, CommunityName = c.Name }).ToListAsync(Ct));
        var groupBName = names.Single(n => n.Id == groupB).GroupName;
        var communityName = names.First().CommunityName;
        await SubscribeAsync(member, groupA, summary: true);
        await SubscribeAsync(member, groupB, summary: true);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await PublishAsync(sender, groupA, "C34.1");
        await PublishAsync(sender, groupA, "C18");
        await PublishAsync(sender, groupB, null);
        var mine = await PublishAsync(member, groupA, null);
        await CommentAsync(sender, mine);
        _factory.Time.Advance(TimeSpan.FromHours(21));

        await RunSummaryAsync();

        (await SummaryMailsAsync(member)).Should().ContainSingle();
        await WaitForDeliveryAsync(member.Account.Email, 1);
        var arrived = (await _factory.Mailpit.MessagesToAsync(member.Account.Email, Ct)).Single(m => m.Subject.Contains("case event", StringComparison.Ordinal));
        arrived.Subject.Should().Be("4 new case events in iPath");
        var message = await _factory.Mailpit.MessageAsync(arrived.ID, Ct);
        var text = message.HTML + message.Text + message.Subject;
        text.Should().Contain($"{ApiFactory.PublicBaseUrl}groups/{groupA}").And.Contain($"{ApiFactory.PublicBaseUrl}groups/{groupB}");
        message.Text.Should().Contain($"3 new in {markupName} ({communityName}): ").And.Contain($"1 new in {groupBName} ({communityName}): ");
        message.HTML.Should().Contain("Tumours &lt;i&gt;&amp; more&lt;/i&gt;").And.NotContain("<i>& more</i>", "the names are encoded in the HTML part");
        text.Should().NotContain(TitleMarker).And.NotContain(TextMarker).And.NotContain("C34").And.NotContain("C18")
            .And.NotContain(sender.Account.UserName, "no name of the people behind the events");
        var admin = await AdminAsync();
        var log = (await (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { search = member.Account.Email }, Ct)).Content.ReadFromJsonAsync<PagedResult<MailLogRow>>(D1Scene.JsonOptions, Ct))!;
        log.Items.Should().Contain(r => r.Type == "Notification");
    }

    // D1, D3, D4: nothing new sends nothing; a second run, a run after a restart (a new run) and a later run without events send nothing; the new
    // starts are what the next summary counts from.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Summary_SecondRunsAndNothingNew_SendNothing_ANewEventLaterIsCountedOnce()
    {
        var (group, _, sender, member) = await TwoGroupsAsync("sum-again");
        await SubscribeAsync(member, group, summary: true);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await RunSummaryAsync();
        _factory.Time.Advance(TimeSpan.FromHours(21));
        await RunSummaryAsync();
        (await SummaryMailsAsync(member)).Should().BeEmpty("nothing new, no mail");

        await PublishAsync(sender, group, null);
        await RunSummaryAsync();
        await RunSummaryAsync();
        (await SummaryMailsAsync(member)).Should().ContainSingle("two runs in a row send one mail");

        _factory.Time.Advance(TimeSpan.FromHours(2));
        await RunSummaryAsync();
        _factory.Time.Advance(TimeSpan.FromHours(25));
        await RunSummaryAsync();
        (await SummaryMailsAsync(member)).Should().ContainSingle("the event was counted once");

        await PublishAsync(sender, group, null);
        _factory.Time.Advance(TimeSpan.FromHours(21));
        await RunSummaryAsync();
        (await SummaryMailsAsync(member)).Should().HaveCount(2);
    }

    // D3: events inside the first hours of a window wait: the group's counting start is younger than the gap.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Summary_WindowYoungerThanTheGap_WaitsForTheNextRun()
    {
        var (group, _, sender, member) = await TwoGroupsAsync("sum-young");
        await SubscribeAsync(member, group, summary: true);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await PublishAsync(sender, group, null);
        _factory.Time.Advance(TimeSpan.FromHours(5));

        await RunSummaryAsync();

        (await SummaryMailsAsync(member)).Should().BeEmpty("the group's window is five hours old");
        _factory.Time.Advance(TimeSpan.FromHours(16));
        await RunSummaryAsync();
        (await SummaryMailsAsync(member)).Should().ContainSingle();
    }

    // D1: who is not eligible. A control with everything right gets the mail, so the rows are not red for another reason.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Summary_NotEligible_SwitchedOff_LeftTheGroup_CannotAct_NewCaseSourceOff_GetNothing()
    {
        var (group, _, sender, control) = await TwoGroupsAsync("sum-who");
        var off = await MemberAsync(group, "sum-who-off");
        var left = await MemberAsync(group, "sum-who-left");
        var locked = await MemberAsync(group, "sum-who-locked");
        var noSource = await MemberAsync(group, "sum-who-nosource");
        await SubscribeAsync(control, group, summary: true);
        await SubscribeAsync(off, group, summary: false, newCase: false);
        await SubscribeAsync(left, group, summary: true);
        await SubscribeAsync(locked, group, summary: true);
        await SubscribeAsync(noSource, group, summary: true, newCase: false);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await PublishAsync(sender, group, null);
        await _factory.SaveAsync(db => db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == group && m.UserId == left.Account.Id)), Ct);
        await _factory.MakeUnableToActAsync(locked.Account.Id, UnableToAct.Locked);
        _factory.Time.Advance(TimeSpan.FromHours(21));

        await RunSummaryAsync();

        (await SummaryMailsAsync(control)).Should().ContainSingle();
        foreach (var person in new[] { off, left, locked, noSource })
        {
            (await SummaryMailsAsync(person)).Should().BeEmpty(person.Account.UserName);
        }
    }

    // ---- helpers ----

    private async Task<(Guid GroupA, Guid GroupB, Person Sender, Person Member)> TwoGroupsAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "NOTIF1 summary");
        var groupA = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var groupB = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var sender = await SignedAsync(prefix + "-s");
        var member = await SignedAsync(prefix + "-m");
        foreach (var group in new[] { groupA.Id, groupB.Id })
        {
            await _factory.AddGroupMemberAsync(group, sender.Account.Id, Ct);
            await _factory.AddGroupMemberAsync(group, member.Account.Id, Ct);
        }

        return (groupA.Id, groupB.Id, sender, member);
    }

    private async Task<Person> MemberAsync(Guid group, string prefix)
    {
        var person = await SignedAsync(prefix);
        await _factory.AddGroupMemberAsync(group, person.Account.Id, Ct);
        return person;
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Person(client, account);
    }

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("sum-admin", Ct, Roles.Admin)).Client;

    private static async Task SubscribeAsync(Person person, Guid group, bool summary, bool newCase = true)
    {
        var response = await person.Client.PutAsJsonAsync(
            $"/api/groups/{group}/subscription",
            new { sources = new { newCase, commentOnAnyCase = false, commentOnMyCase = true }, useProfileFilter = true, filterCodes = Array.Empty<string>(), dailySummary = summary },
            Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<Guid> PublishAsync(Person person, Guid group, string? site)
    {
        var created = await person.Client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title = TitleMarker, bodySiteCode = site }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(D1Scene.JsonOptions, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        (await person.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private async Task CommentAsync(Person person, Guid caseId)
    {
        (await person.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = TextMarker }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time
    }

    private Task<List<(Guid Id, JobStatus Status)>> SummaryMailsAsync(Person person) => _factory.WithDbContextAsync(async db =>
        (await db.MailMessages.AsNoTracking().Where(m => m.Recipient == person.Account.Email && m.TemplateName == NotificationSummaryMail.Name).Select(m => new { m.Id, m.Status }).ToListAsync(Ct))
        .Select(m => (m.Id, m.Status)).ToList());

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

public sealed class SqliteNotificationSummaryTests(SqliteApiFactory factory) : NotificationSummaryTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNotificationSummaryTests(PostgresApiFactory factory) : NotificationSummaryTests(factory), IClassFixture<PostgresApiFactory>;
