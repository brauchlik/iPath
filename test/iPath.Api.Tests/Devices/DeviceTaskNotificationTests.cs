using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Notifications;
using iPath.Application.TaskAssignments;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using iPath.Domain.TaskAssignments;

namespace iPath.Api.Tests.Devices;

// MOB8: the phone app lists and answers its own tasks and reads its bell. Eight routes are marked for devices (the ninth of the brief, the unread
// count, already was); the handlers are the cookie's, so the rules are the same. The neighbours (complete, cancel, take, follow-up, assign, delete
// a message) stay refused by the guard, and a removed or expired device gets 401 everywhere.
public abstract class DeviceTaskNotificationTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Text.Json.JsonSerializerOptions Json = D1Scene.JsonOptions;

    private sealed record Scene(Guid Group, Guid Moderator, HttpClient ModeratorClient, Guid Owner, Guid CaseA, Guid CaseB, HttpClient OneBrowser, Guid One, HttpClient OtherBrowser, Guid Other);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Device_ListsAndAnswersItsOwnTasks_ReadsAndMarksItsOwnBell()
    {
        var s = await SceneAsync("dtn-a");
        var deviceOne = await _factory.PairAsync(s.OneBrowser, "One", Ct);
        var deviceOther = await _factory.PairAsync(s.OtherBrowser, "Other", Ct);
        var waiting = await ProposeAsync(s, s.CaseA, s.One);
        var second = await ProposeAsync(s, s.CaseB, s.One);

        // The lists are the device's account's own: the other account's device sees nothing of them.
        var mine = (await deviceOne.Client.GetFromJsonAsync<MyTasksDto>("/api/tasks/mine?tab=waiting", Json, Ct))!;
        mine.Page.Items.Select(r => r.Task!.Id).Should().BeEquivalentTo([waiting, second]);
        (await deviceOne.Client.GetFromJsonAsync<WaitingTasksDto>("/api/tasks/waiting-count", Json, Ct))!.Waiting.Should().Be(2);
        (await deviceOther.Client.GetFromJsonAsync<MyTasksDto>("/api/tasks/mine?tab=waiting", Json, Ct))!.Page.Items.Should().BeEmpty();
        (await deviceOther.Client.GetFromJsonAsync<WaitingTasksDto>("/api/tasks/waiting-count", Json, Ct))!.Waiting.Should().Be(0);

        var bell = (await deviceOne.Client.GetFromJsonAsync<NotificationPageDto>("/api/notifications", Json, Ct))!;
        bell.Items.Should().HaveCount(2).And.OnlyContain(n => n.Kind == NotificationKind.TaskProposed && !n.Read);
        (await deviceOther.Client.GetFromJsonAsync<NotificationPageDto>("/api/notifications", Json, Ct))!.Items.Should().BeEmpty();
        (await deviceOne.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", Json, Ct))!.Total.Should().Be(2);

        // The other account's device can neither answer the task nor mark the row: the cookie's rules (not the assignee: 403; not its row: 404).
        (await deviceOther.Client.PostAsync($"/api/tasks/{waiting}/accept", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await deviceOther.Client.PostAsync($"/api/notifications/{bell.Items[0].Id}/read", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Accept, then return with a reason; decline the other with and without a reason.
        var accepted = await deviceOne.Client.PostAsync($"/api/tasks/{waiting}/accept", null, Ct);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await accepted.Content.ReadFromJsonAsync<TaskDto>(Json, Ct))!.State.Should().Be(TaskState.Accepted);
        (await deviceOne.Client.PostAsJsonAsync($"/api/tasks/{waiting}/return", new { reason = "On leave" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var declined = await deviceOne.Client.PostAsJsonAsync($"/api/tasks/{second}/decline", new { reason = (string?)null }, Ct);
        declined.StatusCode.Should().Be(HttpStatusCode.OK);
        (await declined.Content.ReadFromJsonAsync<TaskDto>(Json, Ct))!.State.Should().Be(TaskState.Declined);
        (await deviceOne.Client.GetFromJsonAsync<WaitingTasksDto>("/api/tasks/waiting-count", Json, Ct))!.Waiting.Should().Be(0);
        (await deviceOne.Client.GetFromJsonAsync<MyTasksDto>("/api/tasks/mine?tab=done", Json, Ct))!.Page.Items.Should().HaveCount(2);

        // The bell: one row, all rows.
        (await deviceOne.Client.PostAsync($"/api/notifications/{bell.Items[0].Id}/read", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await deviceOne.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", Json, Ct))!.Total.Should().Be(1);
        (await deviceOne.Client.PostAsync("/api/notifications/read-all", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await deviceOne.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", Json, Ct))!.Total.Should().Be(0);

        // What the device did is audited with its id: one entry per answer, on that task, named by the action.
        foreach (var (taskId, action) in new[] { (waiting, "Accept"), (waiting, "Return"), (second, "Decline") })
        {
            var entries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking()
                .Where(e => e.ObjectType == "Task" && e.ObjectId == taskId.ToString() && e.Action == action).ToListAsync(Ct));
            entries.Should().ContainSingle($"{action} of {taskId}").Which.Payload.Should().Contain(deviceOne.Id.ToString());
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Device_NeighboursOfTheNineRoutes_AreRefusedByTheGuard()
    {
        var s = await SceneAsync("dtn-b");
        var device = await _factory.PairAsync(s.OneBrowser, "One", Ct);
        var task = await ProposeAsync(s, s.CaseA, s.One);
        var row = (await device.Client.GetFromJsonAsync<NotificationPageDto>("/api/notifications", Json, Ct))!.Items[0].Id;

        var calls = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Post, $"/api/tasks/{task}/complete"),
            (HttpMethod.Post, $"/api/tasks/{task}/cancel"),
            (HttpMethod.Post, $"/api/cases/{s.CaseA}/tasks"),
            (HttpMethod.Post, $"/api/cases/{s.CaseA}/tasks/take"),
            (HttpMethod.Post, $"/api/cases/{s.CaseA}/tasks/follow-up"),
            (HttpMethod.Get, $"/api/cases/{s.CaseA}/task-candidates"),
            (HttpMethod.Get, $"/api/groups/{s.Group}/tasks"),
            (HttpMethod.Delete, $"/api/notifications/{row}"),
            (HttpMethod.Get, "/api/users/me/notification-settings"),
            (HttpMethod.Put, "/api/users/me/notification-settings"),
        };
        foreach (var (method, url) in calls)
        {
            using var request = new HttpRequestMessage(method, url) { Content = method == HttpMethod.Get ? null : JsonContent.Create(new { }) };
            var response = await device.Client.SendAsync(request, Ct);
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Device.NotAllowed");
        }

        (await TaskStateAsync(task)).Should().Be(TaskState.Proposed, "nothing the guard refused reached a handler");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Device_RemovedOrExpired_Gets401OnEveryRoute()
    {
        var account = await _factory.CreateAccountAsync("dtn-gone", Ct);
        var removed = await _factory.SeedDeviceAsync(account.Id, "Removed", Ct, removed: true);
        var expired = await _factory.SeedDeviceAsync(account.Id, "Expired", Ct, pairedOn: _factory.Time.GetUtcNow().AddDays(-400));
        var any = Guid.NewGuid();
        var calls = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Get, "/api/tasks/mine"),
            (HttpMethod.Get, "/api/tasks/waiting-count"),
            (HttpMethod.Post, $"/api/tasks/{any}/accept"),
            (HttpMethod.Post, $"/api/tasks/{any}/decline"),
            (HttpMethod.Post, $"/api/tasks/{any}/return"),
            (HttpMethod.Get, "/api/notifications"),
            (HttpMethod.Get, "/api/notifications/unread-count"),
            (HttpMethod.Post, $"/api/notifications/{any}/read"),
            (HttpMethod.Post, "/api/notifications/read-all"),
        };

        foreach (var (device, code) in new[] { (removed, "Device.Removed"), (expired, "Device.Expired") })
        {
            foreach (var (method, url) in calls)
            {
                using var request = new HttpRequestMessage(method, url) { Content = method == HttpMethod.Get ? null : JsonContent.Create(new { }) };
                await AccountTests.AssertProblemAsync(await device.Client.SendAsync(request, Ct), HttpStatusCode.Unauthorized, code);
            }
        }
    }

    // ---- scene ----

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "MOB8");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (_, owner) = await _factory.SignedInClientAsync(prefix + "-owner", Ct);
        await _factory.AddGroupMemberAsync(group.Id, owner.Id, Ct);
        var (moderatorClient, moderator) = await _factory.SignedInClientAsync(prefix + "-mod", Ct);
        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        await K1Scene.SetActiveAsync(_factory, group.Id, CommentType.FinalAssessment, true, Ct);
        var (oneBrowser, one) = await ConsultantAsync(group.Id, prefix + "-one");
        var (otherBrowser, other) = await ConsultantAsync(group.Id, prefix + "-other");
        await _factory.SaveAsync(db => db.Groups.Single(g => g.Id == group.Id).SetTaskSettings(AssignmentStrategy.Moderated, null, null, _factory.Time.GetUtcNow()), Ct);
        var a = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct, title: "Case A");
        var b = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct, title: "Case B");
        return new Scene(group.Id, moderator.Id, moderatorClient, owner.Id, a.Id, b.Id, oneBrowser, one.Id, otherBrowser, other.Id);
    }

    private async Task<(HttpClient Client, TestAccount Account)> ConsultantAsync(Guid group, string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddGroupMemberAsync(group, account.Id, Ct);
        await K1Scene.SetConsultantRowAsync(_factory, group, account.Id, Ct);
        await _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == account.Id);
            profile.Update(profile.ToValues() with { IsConsultant = true });
        }, Ct);
        return (client, account);
    }

    private async Task<Guid> ProposeAsync(Scene s, Guid caseId, Guid assignee)
    {
        var response = await s.ModeratorClient.PostAsJsonAsync($"/api/cases/{caseId}/tasks", new { type = "DiagnosticReview", assigneeId = assignee, direct = false }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(Json, Ct))!.Id;
    }

    private Task<TaskState> TaskStateAsync(Guid id) => _factory.WithDbContextAsync(db => db.TaskAssignments.Where(t => t.Id == id).Select(t => t.State).SingleAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDeviceTaskNotificationTests(SqliteApiFactory factory) : DeviceTaskNotificationTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDeviceTaskNotificationTests(PostgresApiFactory factory) : DeviceTaskNotificationTests(factory), IClassFixture<PostgresApiFactory>;
