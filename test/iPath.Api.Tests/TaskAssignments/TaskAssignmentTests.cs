using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Application.Notifications;
using iPath.Application.TaskAssignments;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.TaskAssignments;

// TASK1a, driven from the rule tables in the TASK1a report (project archive): W (who may do what), T (the state table through the API), C (completion by
// comment), N (notifications), Q (queries), S (settings), X (cleanup). The state table itself is also tested without a host (Domain.Tests).
// Each test makes its own community, group, case and accounts.
public abstract class TaskAssignmentTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id, string UserName);

    private sealed record World(Guid Community, Guid Group, Guid Case, Person Owner, Person Moderator, Person Consultant, Person Consultant2, Person Member, Person Outsider, Person Admin, Person CommunityAdmin);

    private sealed record Answer(HttpStatusCode Status, string? Code, TaskDto? Task);

    // ---- W: who may start a task ----

    // W1: anonymous is refused everywhere (401), before any lookup.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Anonymous_IsRefusedOnEveryRoute()
    {
        var anonymous = _factory.CreateBrowser();
        var any = Guid.NewGuid();
        var calls = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Post, $"/api/cases/{any}/tasks"),
            (HttpMethod.Post, $"/api/cases/{any}/tasks/take"),
            (HttpMethod.Post, $"/api/cases/{any}/tasks/follow-up"),
            (HttpMethod.Get, "/api/tasks/mine"),
            (HttpMethod.Get, "/api/tasks/waiting-count"),
            (HttpMethod.Post, $"/api/tasks/{any}/accept"),
            (HttpMethod.Post, $"/api/tasks/{any}/decline"),
            (HttpMethod.Post, $"/api/tasks/{any}/return"),
            (HttpMethod.Post, $"/api/tasks/{any}/complete"),
            (HttpMethod.Post, $"/api/tasks/{any}/cancel"),
            (HttpMethod.Get, $"/api/groups/{any}/tasks"),
            (HttpMethod.Put, $"/api/communities/{any}/task-settings"),
        };

        foreach (var (method, url) in calls)
        {
            var response = await anonymous.SendAsync(new HttpRequestMessage(method, url) { Content = method == HttpMethod.Get ? null : JsonContent.Create(new { }) }, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"{method} {url}");
        }
    }

    // W2: a caller who cannot act is refused (403) whatever the target.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    public async Task CallerWhoCannotAct_Is403_BeforeAnyLookup(UnableToAct state)
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        await _factory.MakeUnableToActAsync(w.Moderator.Id, state);

        (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await w.Moderator.Client.PostAsJsonAsync($"/api/tasks/{Guid.NewGuid()}/cancel", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await w.Moderator.Client.GetAsync("/api/tasks/mine", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // W3 and W4: who may propose or assign. Moderator and system admin: yes. A member, a consultant, the owner: 403 (they see the case). A community admin who
    // is no moderator: 403 (the group's task desk is the moderators' and the system admin's). Somebody who does not see the case: 404.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Moderator", HttpStatusCode.Created, null)]
    [InlineData("Admin", HttpStatusCode.Created, null)]
    [InlineData("CommunityAdmin", HttpStatusCode.Forbidden, "Authorization.Forbidden")]
    [InlineData("Consultant2", HttpStatusCode.Forbidden, "Authorization.Forbidden")]
    [InlineData("Member", HttpStatusCode.Forbidden, "Authorization.Forbidden")]
    [InlineData("Owner", HttpStatusCode.Forbidden, "Authorization.Forbidden")]
    [InlineData("Outsider", HttpStatusCode.NotFound, "Case.NotFound")]
    public async Task Start_WhoMay_DirectAndProposal(string who, HttpStatusCode expected, string? code)
    {
        foreach (var direct in new[] { true, false })
        {
            var w = await WorldAsync(AssignmentStrategy.Moderated);
            var caller = Of(w, who);

            var answer = await StartAsync(caller, w.Case, w.Consultant, direct);

            answer.Status.Should().Be(expected, $"direct={direct}");
            answer.Code.Should().Be(code);
            (await TasksOfAsync(w.Case)).Should().HaveCount(expected == HttpStatusCode.Created ? 1 : 0);
        }
    }

    // W5: a proposal waits, a direct assignment starts accepted; the strategy never blocks a direct assignment, and only the strategies that name
    // moderators or the server allow a proposal.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AssignmentStrategy.None, false)]
    [InlineData(AssignmentStrategy.SelfService, false)]
    [InlineData(AssignmentStrategy.AutoAssign, true)]
    [InlineData(AssignmentStrategy.Moderated, true)]
    [InlineData(AssignmentStrategy.SelfOrModerated, true)]
    public async Task Start_Strategy_DecidesProposals_NeverDirectAssignments(AssignmentStrategy strategy, bool proposalAllowed)
    {
        var w = await WorldAsync(strategy);

        var proposal = await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false);
        proposal.Status.Should().Be(proposalAllowed ? HttpStatusCode.Created : HttpStatusCode.Conflict);
        proposal.Code.Should().Be(proposalAllowed ? null : "Task.StrategyDoesNotAllow");
        if (proposalAllowed)
        {
            proposal.Task.Should().BeEquivalentTo(new { State = TaskState.Proposed, Mode = TaskMode.Moderator, Type = TaskType.DiagnosticReview, Attempt = 1 });
            await CancelAsync(w.Moderator, proposal.Task!.Id);
        }

        var direct = await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true);
        direct.Status.Should().Be(HttpStatusCode.Created);
        direct.Task.Should().BeEquivalentTo(new { State = TaskState.Accepted, Mode = TaskMode.Direct, Type = TaskType.DiagnosticReview });
        direct.Task!.Assignee.UserId.Should().Be(w.Consultant.Id);
        direct.Task.Assigner!.UserId.Should().Be(w.Moderator.Id);
    }

    // W6: who may be the assignee. A review: an available consultant or a moderator of the group; not the owner, a plain member, an outsider, a
    // banned or locked person, a consultant whose profile opt-in is off, a consultant of another group. A follow-up: the case's owner only.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Consultant", "DiagnosticReview", true)]
    [InlineData("Moderator", "DiagnosticReview", true)]
    [InlineData("Owner", "DiagnosticReview", false)]
    [InlineData("Member", "DiagnosticReview", false)]
    [InlineData("Outsider", "DiagnosticReview", false)]
    [InlineData("Owner", "FollowUp", true)]
    [InlineData("Consultant", "FollowUp", false)]
    [InlineData("Moderator", "FollowUp", false)]
    public async Task Start_WhoMayBeAssigned(string assignee, string type, bool allowed)
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);

        var answer = await StartAsync(w.Moderator, w.Case, Of(w, assignee), direct: true, type: type);

        answer.Status.Should().Be(allowed ? HttpStatusCode.Created : HttpStatusCode.Conflict);
        answer.Code.Should().Be(allowed ? null : "Task.AssigneeNotEligible");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_AssigneeWhoCannotActIsBannedOrNoLongerAvailable_Is409()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var banned = await ConsultantAsync(w.Group, "banned");
        var locked = await ConsultantAsync(w.Group, "locked");
        var optedOut = await ConsultantAsync(w.Group, "optout");
        var noRow = await MemberAsync(w.Group, "norow");
        var elsewhere = await ConsultantAsync((await _factory.CreateGroupAsync(w.Community, GroupMembershipMode.Own, Ct)).Id, "elsewhere");
        await _factory.BanGroupMemberAsync(w.Group, banned.Id, "test", Ct);
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);
        await _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == optedOut.Id);
            profile.Update(profile.ToValues() with { IsConsultant = false });
        }, Ct);
        await _factory.AddGroupMemberAsync(w.Group, elsewhere.Id, Ct);

        foreach (var person in new[] { banned, locked, optedOut, noRow, elsewhere })
        {
            var answer = await StartAsync(w.Moderator, w.Case, person, direct: true);
            answer.Status.Should().Be(HttpStatusCode.Conflict, person.UserName);
            answer.Code.Should().Be("Task.AssigneeNotEligible", person.UserName);
        }

        (await TasksOfAsync(w.Case)).Should().BeEmpty();
    }

    // W7: bad input is 400 and stores nothing: unknown type, no person, over-long note, a deadline in the past or beyond a year.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_BadInput_400_NothingStored()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var now = _factory.Time.GetUtcNow();

        (await StartAsync(w.Moderator, w.Case, w.Consultant, true, type: "Nonsense")).Code.Should().Be("Task.TypeInvalid");
        (await w.Moderator.Client.PostAsJsonAsync($"/api/cases/{w.Case}/tasks", new { type = "DiagnosticReview", direct = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StartAsync(w.Moderator, w.Case, w.Consultant, true, note: new string('x', 501))).Code.Should().Be("Task.NoteInvalid");
        (await StartAsync(w.Moderator, w.Case, w.Consultant, true, deadline: now.AddMinutes(-1))).Code.Should().Be("Task.DeadlineInvalid");
        (await StartAsync(w.Moderator, w.Case, w.Consultant, true, deadline: now.AddDays(400))).Code.Should().Be("Task.DeadlineInvalid");
        (await TasksOfAsync(w.Case)).Should().BeEmpty();

        var good = await StartAsync(w.Moderator, w.Case, w.Consultant, true, note: "Please look at the margins", deadline: now.AddDays(3));
        good.Status.Should().Be(HttpStatusCode.Created);
        good.Task.Should().BeEquivalentTo(new { Note = "Please look at the margins", Deadline = (DateTimeOffset?)now.AddDays(3) });
    }

    // W8: tasks are for published cases; a moderator sees an unpublished case but cannot start a task on it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_CaseNotPublished_409_ForAModerator_404_ForAConsultant()
    {
        var w = await WorldAsync(AssignmentStrategy.SelfOrModerated);
        var unpublished = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Unpublished, Ct);

        var assign = await StartAsync(w.Moderator, unpublished.Id, w.Consultant, direct: true);
        assign.Status.Should().Be(HttpStatusCode.Conflict);
        assign.Code.Should().Be("Task.CaseNotPublished");
        (await TakeAsync(w.Consultant, unpublished.Id)).Status.Should().Be(HttpStatusCode.NotFound);
        (await TasksOfAsync(unpublished.Id)).Should().BeEmpty();
    }

    // W9: at most one open task of one type per case; a follow-up may run beside a review; a closed task frees the case.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OneOpenTaskPerCaseAndType_ClosedTasksFreeTheCase()
    {
        var w = await WorldAsync(AssignmentStrategy.SelfOrModerated);

        var first = await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false);
        first.Status.Should().Be(HttpStatusCode.Created);
        (await StartAsync(w.Moderator, w.Case, w.Consultant2, direct: true)).Code.Should().Be("Task.AlreadyOpen");
        (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false)).Code.Should().Be("Task.AlreadyOpen");
        (await TakeAsync(w.Consultant2, w.Case)).Code.Should().Be("Task.AlreadyOpen");
        (await StartAsync(w.Moderator, w.Case, w.Owner, direct: true, type: "FollowUp")).Status.Should().Be(HttpStatusCode.Created);
        (await RequestFollowUpAsync(w.Owner, w.Case)).Code.Should().Be("Task.AlreadyOpen");

        (await CancelAsync(w.Moderator, first.Task!.Id)).Status.Should().Be(HttpStatusCode.OK);

        (await StartAsync(w.Moderator, w.Case, w.Consultant2, direct: true)).Status.Should().Be(HttpStatusCode.Created);
        (await TasksOfAsync(w.Case)).Count(t => t.State is TaskState.Proposed or TaskState.Accepted && t.Type == TaskType.DiagnosticReview).Should().Be(1);
    }

    // The database holds the same line: a second open task of one type for one case is rejected by the unique index, a closed one is not counted.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OneOpenTask_TheUniqueIndexHoldsTheLine_EvenPastTheHandlers()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db => db.TaskAssignments.Add(TaskAssignment.Propose(Guid.CreateVersion7(), w.Case, TaskType.DiagnosticReview, w.Consultant.Id, w.Moderator.Id, null, null, now)), Ct);

        var second = () => _factory.SaveAsync(db => db.TaskAssignments.Add(TaskAssignment.Propose(Guid.CreateVersion7(), w.Case, TaskType.DiagnosticReview, w.Consultant2.Id, w.Moderator.Id, null, null, now)), Ct);
        await second.Should().ThrowAsync<DbUpdateException>();

        await SeedAsync(w, TaskState.Cancelled, assignee: w.Consultant2);
        await SeedAsync(w, TaskState.Declined, assignee: w.Consultant2);
        (await TasksOfAsync(w.Case)).Should().HaveCount(3);
    }

    // W10: "Take this case". Only under SelfService and SelfOrModerated; only an available consultant who is not the owner; it starts accepted (Self).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AssignmentStrategy.None, false)]
    [InlineData(AssignmentStrategy.SelfService, true)]
    [InlineData(AssignmentStrategy.AutoAssign, false)]
    [InlineData(AssignmentStrategy.Moderated, false)]
    [InlineData(AssignmentStrategy.SelfOrModerated, true)]
    public async Task Take_OnlyWhereTheStrategyAllowsIt(AssignmentStrategy strategy, bool allowed)
    {
        var w = await WorldAsync(strategy);

        var answer = await TakeAsync(w.Consultant, w.Case);

        answer.Status.Should().Be(allowed ? HttpStatusCode.Created : HttpStatusCode.Conflict);
        answer.Code.Should().Be(allowed ? null : "Task.StrategyDoesNotAllow");
        if (allowed)
        {
            answer.Task.Should().BeEquivalentTo(new { State = TaskState.Accepted, Mode = TaskMode.Self, Type = TaskType.DiagnosticReview });
            answer.Task!.Assignee.UserId.Should().Be(w.Consultant.Id);
            answer.Task.Actions.Should().BeEquivalentTo([TaskAction.Complete, TaskAction.Return]);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Member", HttpStatusCode.Forbidden)]
    [InlineData("Moderator", HttpStatusCode.Forbidden)]
    [InlineData("Owner", HttpStatusCode.Forbidden)]
    [InlineData("CommunityAdmin", HttpStatusCode.Forbidden)]
    [InlineData("Outsider", HttpStatusCode.NotFound)]
    public async Task Take_WhoIsNoConsultantOfTheGroup_IsRefused(string who, HttpStatusCode expected)
    {
        var w = await WorldAsync(AssignmentStrategy.SelfService);

        (await TakeAsync(Of(w, who), w.Case)).Status.Should().Be(expected);

        (await TasksOfAsync(w.Case)).Should().BeEmpty();
    }

    // W11: the case owner asks for a follow-up on their own case: a follow-up task for them (Self, accepted). Nobody else may; a closed one frees the case.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Owner", HttpStatusCode.Created)]
    [InlineData("Moderator", HttpStatusCode.Forbidden)]
    [InlineData("Consultant", HttpStatusCode.Forbidden)]
    [InlineData("Admin", HttpStatusCode.Forbidden)]
    [InlineData("Outsider", HttpStatusCode.NotFound)]
    public async Task FollowUp_OnlyTheOwnerRequestsIt(string who, HttpStatusCode expected)
    {
        var w = await WorldAsync(AssignmentStrategy.None);

        var answer = await RequestFollowUpAsync(Of(w, who), w.Case, "Please add the outcome");

        answer.Status.Should().Be(expected);
        if (expected == HttpStatusCode.Created)
        {
            answer.Task.Should().BeEquivalentTo(new { State = TaskState.Accepted, Mode = TaskMode.Self, Type = TaskType.FollowUp, Note = "Please add the outcome" });
            answer.Task!.Assignee.UserId.Should().Be(w.Owner.Id);
        }
    }

    // ---- T: the state table through the API ----

    // Every state a task can be in, every action the API offers, by the person who may take it (the assignee; a moderator for cancel): the table
    // decides between 200 and 409. 'Expire' has no call (the timeout is TASK1b).
    public static TheoryData<TaskState, string> StateTable()
    {
        var data = new TheoryData<TaskState, string>();
        foreach (var state in Enum.GetValues<TaskState>())
        {
            foreach (var action in new[] { "accept", "decline", "return", "complete", "cancel" })
            {
                data.Add(state, action);
            }
        }

        return data;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateTable))]
    public async Task Action_InEveryState_FollowsTheTable(TaskState state, string action)
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var id = await SeedAsync(w, state);
        var caller = action == "cancel" ? w.Moderator : w.Consultant;
        var expected = TaskTransitions.Next(state, Enum.Parse<TaskAction>(action, ignoreCase: true));

        var answer = await ActAsync(caller, id, action, action == "return" ? "Not my field" : null);

        answer.Status.Should().Be(expected is null ? HttpStatusCode.Conflict : HttpStatusCode.OK);
        if (expected is { } next)
        {
            answer.Task!.State.Should().Be(next);
            (await TaskAsync(id)).State.Should().Be(next);
        }
        else
        {
            answer.Code.Should().Be("Task.NotInThisState");
            (await TaskAsync(id)).State.Should().Be(state, "a refused action changes nothing");
        }
    }

    // T2: the whole path, with the stamps and the answers' actions.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Proposal_AcceptedThenCompleted_StampsAndActions()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var proposed = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false)).Task!;
        proposed.Actions.Should().BeEquivalentTo([TaskAction.Cancel], "the moderator who proposed it may only cancel");

        var accepted = (await ActAsync(w.Consultant, proposed.Id, "accept")).Task!;
        accepted.State.Should().Be(TaskState.Accepted);
        accepted.AcceptedOn.Should().NotBeNull();
        accepted.Actions.Should().BeEquivalentTo([TaskAction.Complete, TaskAction.Return]);

        var done = (await ActAsync(w.Consultant, proposed.Id, "complete")).Task!;
        done.State.Should().Be(TaskState.Completed);
        done.ClosedOn.Should().NotBeNull();
        done.Actions.Should().BeEmpty();
        (await TaskAsync(proposed.Id)).Should().BeEquivalentTo(new { State = TaskState.Completed, ClosedById = (Guid?)w.Consultant.Id });
    }

    // T2b: the audit holds ids and states only: who did what to the task, never the note or the reason.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Audit_RecordsTheTaskAndEveryChange_WithoutNoteOrReason()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var id = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false, note: "AUDIT-NOTE")).Task!.Id;
        await ActAsync(w.Consultant, id, "accept");
        await ActAsync(w.Consultant, id, "return", "AUDIT-REASON");

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.Where(a => a.ObjectType == "Task" && a.ObjectId == id.ToString()).OrderBy(a => a.OccurredOn).ThenBy(a => a.Id).ToListAsync(Ct));

        entries.Select(e => e.Action).Should().BeEquivalentTo(["Created", "Accept", "Return"]);
        entries.Select(e => e.UserId).Distinct().Should().BeEquivalentTo([w.Moderator.Id.ToString(), w.Consultant.Id.ToString()]);
        entries.Select(e => e.Payload).Should().NotContain(p => p.Contains("AUDIT-NOTE") || p.Contains("AUDIT-REASON"));
    }

    // T3: a decline costs nothing (reason optional, no count, no penalty) and leaves the case free; a return needs a reason and leaves it free; a cancel
    // leaves it free. Each can be followed by a new task.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeclineReturnCancel_LeaveTheCaseFree_ReasonRules()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);

        var first = (await StartAsync(w.Moderator, w.Case, w.Consultant, false)).Task!;
        (await ActAsync(w.Consultant, first.Id, "decline")).Task.Should().BeEquivalentTo(new { State = TaskState.Declined, Reason = (string?)null });
        var second = (await StartAsync(w.Moderator, w.Case, w.Consultant2, false)).Task!;
        (await ActAsync(w.Consultant2, second.Id, "decline", "On holiday")).Task.Should().BeEquivalentTo(new { State = TaskState.Declined, Reason = "On holiday" });

        var third = (await StartAsync(w.Moderator, w.Case, w.Consultant, true)).Task!;
        var noReason = await ActAsync(w.Consultant, third.Id, "return");
        noReason.Status.Should().Be(HttpStatusCode.BadRequest);
        noReason.Code.Should().Be("Task.ReasonRequired");
        (await ActAsync(w.Consultant, third.Id, "return", "   ")).Code.Should().Be("Task.ReasonRequired");
        (await ActAsync(w.Consultant, third.Id, "return", new string('x', 501))).Code.Should().Be("Task.ReasonInvalid");
        (await TaskAsync(third.Id)).State.Should().Be(TaskState.Accepted, "a refused return changes nothing");
        (await ActAsync(w.Consultant, third.Id, "return", "Wrong specialty")).Task.Should().BeEquivalentTo(new { State = TaskState.Returned, Reason = "Wrong specialty" });

        var fourth = (await StartAsync(w.Moderator, w.Case, w.Consultant2, true)).Task!;
        (await ActAsync(w.Moderator, fourth.Id, "cancel", "Reassigned")).Task.Should().BeEquivalentTo(new { State = TaskState.Cancelled, Reason = "Reassigned" });

        (await TasksOfAsync(w.Case)).Where(t => t.State is TaskState.Proposed or TaskState.Accepted).Should().BeEmpty();
        (await StartAsync(w.Moderator, w.Case, w.Consultant, true)).Status.Should().Be(HttpStatusCode.Created);
        (await TasksOfAsync(w.Case)).Should().HaveCount(5, "every closed task stays as history");
    }

    // T4: who may act on a task. The assignee for accept, decline, return and complete; a moderator or system admin for cancel. Everyone else who sees the
    // case: 403 (also a moderator accepting for somebody else, an admin completing, the assignee cancelling). Whoever does not see the case, and an
    // unknown id: 404 with the same body.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Action_WhoMay_AndTheSameAnswerForAnUnknownTask()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var proposed = (await StartAsync(w.Moderator, w.Case, w.Consultant, false)).Task!.Id;

        foreach (var (person, action) in new[] { (w.Moderator, "accept"), (w.Admin, "accept"), (w.Consultant2, "accept"), (w.Member, "decline"), (w.Owner, "complete"), (w.Consultant, "cancel"), (w.Member, "cancel"), (w.CommunityAdmin, "cancel") })
        {
            var answer = await ActAsync(person, proposed, action);
            answer.Status.Should().Be(HttpStatusCode.Forbidden, $"{person.UserName} {action}");
        }

        var unknown = await w.Outsider.Client.PostAsJsonAsync($"/api/tasks/{Guid.NewGuid()}/accept", new { }, Ct);
        var hidden = await w.Outsider.Client.PostAsJsonAsync($"/api/tasks/{proposed}/accept", new { }, Ct);
        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Problem(hidden)).Should().Be(await Problem(unknown));
        (await TaskAsync(proposed)).State.Should().Be(TaskState.Proposed);

        (await ActAsync(w.Admin, proposed, "cancel")).Status.Should().Be(HttpStatusCode.OK);
    }

    // T5 / X2: a person who loses effective membership does not keep acting rights (removed, banned in the group, banned in the community), and the task
    // leaves their lists; a moderator can still cancel it.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("removed")]
    [InlineData("group-ban")]
    [InlineData("community-ban")]
    public async Task Assignee_WhoLosesMembership_LosesTheRightsAndTheListEntry(string how)
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var proposed = (await StartAsync(w.Moderator, w.Case, w.Consultant, false)).Task!.Id;
        (await WaitingCountAsync(w.Consultant)).Should().Be(1);
        await _factory.SaveAsync(db =>
        {
            var now = _factory.Time.GetUtcNow();
            switch (how)
            {
                case "removed":
                    db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == w.Group && m.UserId == w.Consultant.Id));
                    break;
                case "group-ban":
                    db.GroupMembers.Single(m => m.GroupId == w.Group && m.UserId == w.Consultant.Id).Change(GroupRole.Banned, false, "test", now);
                    break;
                default:
                    db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(), w.Community, w.Consultant.Id, CommunityRole.Banned, now));
                    break;
            }
        }, Ct);

        (await ActAsync(w.Consultant, proposed, "accept")).Status.Should().NotBe(HttpStatusCode.OK);
        (await ActAsync(w.Consultant, proposed, "decline")).Status.Should().NotBe(HttpStatusCode.OK);
        (await TaskAsync(proposed)).State.Should().Be(TaskState.Proposed);
        (await WaitingCountAsync(w.Consultant)).Should().Be(0);
        (await MyTasksAsync(w.Consultant, "waiting")).Page.Items.Should().BeEmpty();
        (await ActAsync(w.Moderator, proposed, "cancel")).Status.Should().Be(HttpStatusCode.OK);
    }

    // ---- C: completion by comment ----

    // C1: a FinalAssessment comment by the assignee completes the open review (in the comment's own save); a task still proposed is accepted first,
    // through the table. A plain comment, another person's final assessment and a follow-up comment do not.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FinalAssessmentByTheAssignee_CompletesTheReview_OnlyThat()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var review = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;
        var followUp = (await StartAsync(w.Moderator, w.Case, w.Owner, direct: true, type: "FollowUp")).Task!.Id;

        (await CommentAsync(w.Consultant, w.Case, "Just a thought", "Comment")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await CommentAsync(w.Moderator, w.Case, "The moderator's assessment", "FinalAssessment")).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the task is completed at publication, not when the comment is saved
        (await TaskAsync(review)).State.Should().Be(TaskState.Accepted, "a plain comment and another person's final assessment complete nothing");

        (await CommentAsync(w.Consultant, w.Case, "Benign lesion", "FinalAssessment")).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the task is completed at publication, not when the comment is saved

        (await TaskAsync(review)).Should().BeEquivalentTo(new { State = TaskState.Completed, ClosedById = (Guid?)w.Consultant.Id });
        (await TaskAsync(followUp)).State.Should().Be(TaskState.Accepted, "a final assessment does not complete a follow-up");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FinalAssessment_OnAProposedTask_AcceptsAndCompletes_BothThroughTheTable()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var proposed = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false)).Task!.Id;

        (await CommentAsync(w.Consultant, w.Case, "Done already", "FinalAssessment")).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the task is completed at publication, not when the comment is saved

        var task = await TaskAsync(proposed);
        task.State.Should().Be(TaskState.Completed);
        task.AcceptedOn.Should().NotBeNull();
        (await WaitingCountAsync(w.Consultant)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FollowUpComment_ByTheOwner_CompletesTheFollowUp_OnlyThat()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var followUp = (await RequestFollowUpAsync(w.Owner, w.Case)).Task!.Id;
        var review = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;

        (await CommentAsync(w.Owner, w.Case, "Patient is well", "FollowUp")).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the task is completed at publication, not when the comment is saved

        (await TaskAsync(followUp)).State.Should().Be(TaskState.Completed);
        (await TaskAsync(review)).State.Should().Be(TaskState.Accepted);
        (await RequestFollowUpAsync(w.Owner, w.Case)).Status.Should().Be(HttpStatusCode.Created, "the closed follow-up frees the case");
    }

    // C2: in a blind case the review is completed too, but nobody is told (no TaskCompleted row): no notification says that an opinion was given.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_FinalAssessmentCompletes_ButNotifiesNobody_DoneByButtonDoes()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == w.Case)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var review = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;

        (await CommentAsync(w.Consultant, w.Case, "Blind opinion", "FinalAssessment")).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the task is completed at publication, not when the comment is saved

        (await TaskAsync(review)).State.Should().Be(TaskState.Completed);
        (await RowsAsync(w.Case, NotificationKind.TaskCompleted)).Should().BeEmpty();
        (await RowsAsync(w.Case)).Should().NotContain(n => n.Kind == NotificationKind.CaseComment, "blind comments notify nobody (N1a)");

        var other = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == other.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var byButton = (await StartAsync(w.Moderator, other.Id, w.Consultant, direct: true)).Task!.Id;
        (await ActAsync(w.Consultant, byButton, "complete")).Status.Should().Be(HttpStatusCode.OK);
        (await RowsAsync(other.Id, NotificationKind.TaskCompleted)).Should().ContainSingle().Which.OwnerId.Should().Be(w.Moderator.Id);
    }

    // ---- N: notifications ----

    // N1 to N3: proposal and direct assignment tell the assignee, never the actor; the row holds ids and a fixed subject only; the bell lists the actor and
    // the case; the unread count and the waiting count read right. A moderator who assigns themself is told nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assigning_TellsTheAssignee_NeverTheActor_IdsOnly_BellAndCountsRead()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);

        var proposal = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false, note: "SECRET-NOTE-TEXT")).Task!;

        var rows = await RowsAsync(w.Case);
        rows.Should().ContainSingle();
        rows[0].Should().BeEquivalentTo(new { Kind = NotificationKind.TaskProposed, Subject = "task.proposed", OwnerId = w.Consultant.Id, ActorId = (Guid?)w.Moderator.Id, CaseId = (Guid?)w.Case });
        JsonSerializer.Serialize(rows).Should().NotContain("SECRET-NOTE-TEXT", "a notification carries ids and a fixed subject");

        var bell = (await ListAsync(w.Consultant)).Single();
        bell.Should().BeEquivalentTo(new { Kind = NotificationKind.TaskProposed, Text = (string?)null, CaseId = (Guid?)w.Case, CaseTitle = "Task case", GroupId = (Guid?)w.Group, Read = false });
        bell.Actor!.UserId.Should().Be(w.Moderator.Id);
        (await w.Consultant.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", JsonOptions, Ct)).Should().Be(new UnreadCountDto(1, 0, 1, 1));
        (await w.Consultant.Client.GetStringAsync("/api/notifications/unread-count", Ct)).Should().Be("""{"total":1,"messages":0,"cases":1,"tasksWaiting":1}""");
        (await WaitingCountAsync(w.Consultant)).Should().Be(1);
        (await ListAsync(w.Moderator)).Should().BeEmpty("never the actor");

        await ActAsync(w.Consultant, proposal.Id, "accept");
        (await WaitingCountAsync(w.Consultant)).Should().Be(0, "accepted: no longer waiting");
        (await w.Consultant.Client.GetStringAsync("/api/notifications/unread-count", Ct)).Should().Be("""{"total":1,"messages":0,"cases":1}""", "no tasksWaiting member while it is 0");
        await ActAsync(w.Moderator, proposal.Id, "cancel");

        (await StartAsync(w.Moderator, w.Case, w.Moderator, direct: true)).Status.Should().Be(HttpStatusCode.Created);
        (await ListAsync(w.Moderator)).Should().BeEmpty("a moderator who assigns themself is the actor");

        var direct = await RowsAsync(w.Case, NotificationKind.TaskAssigned);
        direct.Should().BeEmpty("the direct task of the moderator told nobody");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DirectAssignment_TellsTheAssignee_WithTheAssignedKind()
    {
        var w = await WorldAsync(AssignmentStrategy.None);

        await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true);

        (await RowsAsync(w.Case)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Kind = NotificationKind.TaskAssigned, Subject = "task.assigned", OwnerId = w.Consultant.Id });
        (await ListAsync(w.Consultant)).Single().Kind.Should().Be(NotificationKind.TaskAssigned);
    }

    // N4: an assigner who cannot act any more is not told that the task is done (and nobody else is told in their place).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Done_AnAssignerWhoCannotActAnyMore_IsNotTold()
    {
        var w = await WorldAsync(AssignmentStrategy.None);
        var id = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;
        await _factory.MakeUnableToActAsync(w.Moderator.Id, UnableToAct.Locked);

        (await ActAsync(w.Consultant, id, "complete")).Status.Should().Be(HttpStatusCode.OK);

        (await RowsAsync(w.Case, NotificationKind.TaskCompleted)).Should().BeEmpty();
    }

    // N5: decline and return tell the assigner (when somebody else assigned it and still moderates the group); with no such assigner (the person took it
    // themself) every moderator is told. Never the person who declined or returned.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeclineAndReturn_TellTheAssigner_OrTheModerators_NeverTheActor()
    {
        var w = await WorldAsync(AssignmentStrategy.SelfOrModerated);
        var second = await ModeratorAsync(w.Group, "mod2");

        var declined = (await StartAsync(w.Moderator, w.Case, w.Consultant, false)).Task!.Id;
        await ActAsync(w.Consultant, declined, "decline", "No time");
        (await RowsAsync(w.Case, NotificationKind.TaskDeclined)).Select(n => n.OwnerId).Should().Equal(w.Moderator.Id);

        var returned = (await StartAsync(w.Moderator, w.Case, w.Consultant, true)).Task!.Id;
        await ActAsync(w.Consultant, returned, "return", "Not my field");
        (await RowsAsync(w.Case, NotificationKind.TaskReturned)).Select(n => n.OwnerId).Should().Equal(w.Moderator.Id);

        var mine = (await TakeAsync(w.Consultant2, w.Case)).Task!.Id;
        await ActAsync(w.Consultant2, mine, "return", "Changed my mind");
        (await RowsAsync(w.Case, NotificationKind.TaskReturned)).Select(n => n.OwnerId).Should().BeEquivalentTo([w.Moderator.Id, w.Moderator.Id, second.Id], "a task taken by oneself tells every moderator");

        var all = await RowsAsync(w.Case);
        all.Should().NotContain(n => n.OwnerId == w.Consultant.Id && n.Kind != NotificationKind.TaskProposed && n.Kind != NotificationKind.TaskAssigned);
        all.Should().NotContain(n => n.OwnerId == w.Consultant2.Id);
        all.Where(n => n.Kind is NotificationKind.TaskDeclined or NotificationKind.TaskReturned).Should().OnlyContain(n => n.Subject.StartsWith("task.", StringComparison.Ordinal));
    }

    // N6: a moderator who is no longer one (or cannot act) is not told; the others are.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Return_ToAnAssignerWhoNoLongerModerates_GoesToTheModerators()
    {
        var w = await WorldAsync(AssignmentStrategy.None);
        var other = await ModeratorAsync(w.Group, "mod-other");
        var id = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;
        await _factory.SaveAsync(db => db.GroupMembers.Single(m => m.GroupId == w.Group && m.UserId == w.Moderator.Id).Change(GroupRole.Member, false, null, _factory.Time.GetUtcNow()), Ct);

        await ActAsync(w.Consultant, id, "return", "Cannot do it");

        (await RowsAsync(w.Case, NotificationKind.TaskReturned)).Select(n => n.OwnerId).Should().Equal(other.Id);
    }

    // N7: done tells the assigner; with a self-taken review it tells the case owner; a self-made follow-up tells nobody.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Done_TellsTheAssigner_OrTheOwner_NeverTheActor()
    {
        var w = await WorldAsync(AssignmentStrategy.SelfOrModerated);

        var assigned = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: true)).Task!.Id;
        await ActAsync(w.Consultant, assigned, "complete");
        (await RowsAsync(w.Case, NotificationKind.TaskCompleted)).Select(n => n.OwnerId).Should().Equal(w.Moderator.Id);

        var taken = (await TakeAsync(w.Consultant2, w.Case)).Task!.Id;
        await ActAsync(w.Consultant2, taken, "complete");
        (await RowsAsync(w.Case, NotificationKind.TaskCompleted)).Select(n => n.OwnerId).Should().BeEquivalentTo([w.Moderator.Id, w.Owner.Id]);
        (await ListAsync(w.Owner)).Single(n => n.Kind == NotificationKind.TaskCompleted).Actor!.UserId.Should().Be(w.Consultant2.Id);

        var followUp = (await RequestFollowUpAsync(w.Owner, w.Case)).Task!.Id;
        await ActAsync(w.Owner, followUp, "complete");
        (await RowsAsync(w.Case, NotificationKind.TaskCompleted)).Should().HaveCount(2, "the owner completing their own follow-up tells nobody");
    }

    // N8: accept tells nobody; cancel tells the assignee (TaskCancelled, TASK1b; the recipient rules are tested in AutoAssignTests); no task event is a mail (unless the person
    // switched "Email me about tasks" on, off by default: TaskMailTests, TASKMAIL1) or a
    // daily-summary line (the summary counts case events only).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Accept_TellsNobody_Cancel_TellsTheAssignee_TaskEventsAreNoMail()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var mailsBefore = await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct));
        var id = (await StartAsync(w.Moderator, w.Case, w.Consultant, false)).Task!.Id;

        await ActAsync(w.Consultant, id, "accept");
        await ActAsync(w.Moderator, id, "cancel");

        (await RowsAsync(w.Case)).Select(n => (n.Kind, n.OwnerId)).Should().BeEquivalentTo([(NotificationKind.TaskProposed, w.Consultant.Id), (NotificationKind.TaskCancelled, w.Consultant.Id)]);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct))).Should().Be(mailsBefore);
    }

    // ---- Q: queries ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyTasks_ThreeTabsAndCounts_Paged_NewestFirst()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var cases = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            cases.Add((await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct)).Id);
        }

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var waiting = new List<Guid>();
        foreach (var caseId in cases.Take(3))
        {
            waiting.Add((await StartAsync(w.Moderator, caseId, w.Consultant, direct: false)).Task!.Id);
            _factory.Time.Advance(TimeSpan.FromMinutes(1));
        }

        var inProgress = (await StartAsync(w.Moderator, cases[3], w.Consultant, direct: true)).Task!.Id;
        var declined = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false)).Task!.Id;
        await ActAsync(w.Consultant, declined, "decline");

        var firstPage = await MyTasksAsync(w.Consultant, "waiting", pageSize: 2);
        firstPage.Counts.Should().Be(new TaskCountsDto(3, 1, 1));
        firstPage.Page.TotalCount.Should().Be(3);
        firstPage.Page.Items.Select(r => r.Task!.Id).Should().Equal([waiting[2], waiting[1]], "newest first");
        firstPage.Page.Items[0].Case.Should().BeEquivalentTo(new { CaseId = cases[2], GroupId = w.Group });
        firstPage.Page.Items[0].Case.Title.Should().NotBeNullOrEmpty();
        firstPage.Page.Items[0].Case.GroupName.Should().NotBeNullOrEmpty();
        (await MyTasksAsync(w.Consultant, "waiting", page: 2, pageSize: 2)).Page.Items.Select(r => r.Task!.Id).Should().Equal(waiting[0]);
        (await MyTasksAsync(w.Consultant, "inProgress")).Page.Items.Select(r => r.Task!.Id).Should().Equal(inProgress);
        (await MyTasksAsync(w.Consultant, "done")).Page.Items.Select(r => r.Task!.Id).Should().Equal(declined);
        (await MyTasksAsync(w.Consultant2, "waiting")).Counts.Should().Be(new TaskCountsDto(0, 0, 0), "only my own tasks");

        (await w.Consultant.Client.GetAsync("/api/tasks/mine?tab=nonsense", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await w.Consultant.Client.GetAsync("/api/tasks/mine?pageSize=0", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await WaitingCountAsync(w.Consultant)).Should().Be(3);
    }

    // Q2: the group's task desk. Moderators and system admins only (404 for somebody who does not see the group, 403 for a member and a community admin).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupTasks_OpenUnassignedHistory_ModeratorsOnly()
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var free = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct, title: "Nobody has this");
        var returnedCase = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct, title: "Given back");
        var taken = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct, title: "Somebody has this");
        var done = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct, title: "Finished");
        await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Draft, Ct, title: "A draft");
        var returned = (await StartAsync(w.Moderator, returnedCase.Id, w.Consultant, true)).Task!.Id;
        await ActAsync(w.Consultant, returned, "return", "Not mine");
        await StartAsync(w.Moderator, taken.Id, w.Consultant, direct: true);
        var finished = (await StartAsync(w.Moderator, done.Id, w.Consultant, direct: true)).Task!.Id;
        await ActAsync(w.Consultant, finished, "complete");

        var open = await GroupTasksAsync(w.Moderator, w.Group, "open");
        open.Items.Should().ContainSingle().Which.Case.Title.Should().Be("Somebody has this");
        open.Items[0].Task!.Actions.Should().BeEquivalentTo([TaskAction.Cancel]);

        var unassigned = await GroupTasksAsync(w.Moderator, w.Group, "unassigned");
        unassigned.Items.Select(r => r.Case.Title).Should().BeEquivalentTo(["Task case", "Nobody has this", "Given back"], "no draft, no case with an open or completed review");
        var back = unassigned.Items.Single(r => r.Case.Title == "Given back");
        back.Should().BeEquivalentTo(new { LastState = (TaskState?)TaskState.Returned, Attempts = 1, Task = (TaskDto?)null });
        unassigned.Items.Single(r => r.Case.Title == "Nobody has this").Attempts.Should().Be(0);

        var history = await GroupTasksAsync(w.Moderator, w.Group, "history");
        history.Items.Select(r => r.Task!.State).Should().BeEquivalentTo([TaskState.Returned, TaskState.Completed]);
        history.Items.Single(r => r.Task!.State == TaskState.Returned).Task!.Reason.Should().Be("Not mine");

        (await GroupTasksAsync(w.Admin, w.Group, "open")).TotalCount.Should().Be(1);
        foreach (var person in new[] { w.Member, w.Consultant, w.Owner, w.CommunityAdmin })
        {
            (await person.Client.GetAsync($"/api/groups/{w.Group}/tasks", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, person.UserName);
        }

        (await w.Outsider.Client.GetAsync($"/api/groups/{w.Group}/tasks", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await w.Moderator.Client.GetAsync($"/api/groups/{w.Group}/tasks?view=nonsense", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GroupTasksAsync(w.Moderator, w.Group, "unassigned", pageSize: 2)).Items.Should().HaveCount(2);
    }

    // Q3: the task state on the case, for everyone who sees the case: assignee and state, no note, no reason; the flags of what the caller may start.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_ShowTheOpenTask_ToEveryoneWhoSeesTheCase_WithoutNoteOrReason()
    {
        var w = await WorldAsync(AssignmentStrategy.SelfOrModerated);
        var empty = await CaseAsync(w.Member, w.Case);
        empty.Tasks!.Open.Should().BeEmpty();
        empty.Tasks.Can.Should().Be(new CaseTaskRightsDto(false, false, false));
        (await CaseAsync(w.Moderator, w.Case)).Tasks!.Can.Should().Be(new CaseTaskRightsDto(true, false, false));
        (await CaseAsync(w.Consultant, w.Case)).Tasks!.Can.Should().Be(new CaseTaskRightsDto(false, true, false));
        (await CaseAsync(w.Owner, w.Case)).Tasks!.Can.Should().Be(new CaseTaskRightsDto(false, false, true));
        (await CaseAsync(w.Admin, w.Case)).Tasks!.Can.Assign.Should().BeTrue();
        (await CaseAsync(w.CommunityAdmin, w.Case)).Tasks!.Can.Assign.Should().BeFalse("community admins hold the settings, not the task desk");

        var task = (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false, note: "PRIVATE-NOTE")).Task!;
        await ActAsync(w.Consultant, task.Id, "accept");
        await ActAsync(w.Consultant, task.Id, "return", "PRIVATE-REASON");
        await StartAsync(w.Moderator, w.Case, w.Consultant2, direct: true, note: "PRIVATE-NOTE-2");

        foreach (var person in new[] { w.Member, w.Owner, w.Consultant, w.Moderator, w.Admin, w.CommunityAdmin })
        {
            var response = await person.Client.GetAsync($"/api/cases/{w.Case}", Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            text.Should().NotContain("PRIVATE-NOTE").And.NotContain("PRIVATE-REASON", person.UserName);
            var details = JsonSerializer.Deserialize<CaseDto>(text, JsonOptions)!;
            var open = details.Tasks!.Open.Should().ContainSingle().Subject;
            open.Should().BeEquivalentTo(new { State = TaskState.Accepted, Type = TaskType.DiagnosticReview, Mode = TaskMode.Direct });
            open.Assignee.UserId.Should().Be(w.Consultant2.Id);
            open.Assignee.UserName.Should().NotBeNullOrEmpty();
        }

        (await CaseAsync(w.Moderator, w.Case)).Tasks!.Open[0].MyActions.Should().BeEquivalentTo([TaskAction.Cancel]);
        (await CaseAsync(w.Consultant2, w.Case)).Tasks!.Open[0].MyActions.Should().BeEquivalentTo([TaskAction.Complete, TaskAction.Return]);
        (await CaseAsync(w.Member, w.Case)).Tasks!.Open[0].MyActions.Should().BeEmpty();
        (await w.Outsider.Client.GetAsync($"/api/cases/{w.Case}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- S: the settings ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_DefaultsInheritanceAndGroupOverride()
    {
        var w = await WorldAsync(null);
        (await GroupSettingsAsync(w.Moderator, w.Group)).Should().Be(new TaskSettingsDto(null, "None", null, 24, null, 3));

        var community = await w.CommunityAdmin.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", new { strategy = "Moderated", timeoutHours = 48, maxAttempts = 5 }, Ct);
        community.StatusCode.Should().Be(HttpStatusCode.OK);
        (await community.Content.ReadFromJsonAsync<TaskSettingsDto>(JsonOptions, Ct)).Should().Be(new TaskSettingsDto("Moderated", "Moderated", 48, 48, 5, 5));
        (await GroupSettingsAsync(w.Moderator, w.Group)).Should().Be(new TaskSettingsDto(null, "Moderated", null, 48, null, 5), "the group inherits the community");
        (await StartAsync(w.Moderator, w.Case, w.Consultant, direct: false)).Status.Should().Be(HttpStatusCode.Created, "the inherited strategy allows a proposal");

        var own = await SetGroupSettingsAsync(w.Moderator, w.Group, new { strategy = "SelfService", timeoutHours = (int?)6, maxAttempts = (int?)(null) });
        own.Should().Be(new TaskSettingsDto("SelfService", "SelfService", 6, 6, null, 5));
        (await GroupSettingsAsync(w.Moderator, w.Group)).Should().Be(own);
        (await StartAsync(w.Moderator, w.Case, w.Consultant2, direct: false)).Code.Should().Be("Task.StrategyDoesNotAllow", "the group's own strategy wins");

        var back = await SetGroupSettingsAsync(w.Moderator, w.Group, new { strategy = "inherit", timeoutHours = (int?)null, maxAttempts = (int?)null });
        back.Should().Be(new TaskSettingsDto(null, "Moderated", null, 48, null, 5));

        var cleared = await w.Admin.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", new { strategy = (string?)null, timeoutHours = (int?)null, maxAttempts = (int?)null }, Ct);
        (await cleared.Content.ReadFromJsonAsync<TaskSettingsDto>(JsonOptions, Ct)).Should().Be(new TaskSettingsDto(null, "None", null, 24, null, 3));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Nonsense", null, null, "Task.StrategyInvalid")]
    [InlineData(null, 0, null, "Task.TimeoutInvalid")]
    [InlineData(null, 721, null, "Task.TimeoutInvalid")]
    [InlineData(null, null, 0, "Task.MaxAttemptsInvalid")]
    [InlineData(null, null, 21, "Task.MaxAttemptsInvalid")]
    public async Task Settings_BadValues_400_NothingStored(string? strategy, int? hours, int? attempts, string code)
    {
        var w = await WorldAsync(AssignmentStrategy.Moderated);
        var group = await GroupAsync(w.Moderator, w.Group);

        var response = await w.Moderator.Client.PutAsJsonAsync($"/api/groups/{w.Group}/settings", new { version = group.Version, description = "must not be stored", tasks = new { strategy, timeoutHours = hours, maxAttempts = attempts } }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);

        var community = await w.Admin.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", new { strategy, timeoutHours = hours, maxAttempts = attempts }, Ct);
        community.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await community.ProblemCodeAsync(Ct)).Should().Be(code);
        var after = await GroupAsync(w.Moderator, w.Group);
        after.Version.Should().Be(group.Version);
        after.Tasks.Should().Be(group.Tasks);
        after.Description.Should().Be(group.Description, "the whole request is refused, nothing is stored");
        (await _factory.FindCommunityAsync(w.Community, Ct)).TaskStrategy.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_WhoMaySet_GroupModeratorsForTheGroup_CommunityAdminsForTheCommunity()
    {
        var w = await WorldAsync(null);
        var body = new { strategy = "Moderated", timeoutHours = 12, maxAttempts = 2 };

        (await w.Moderator.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await w.Consultant.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await w.CommunityAdmin.Client.PutAsJsonAsync($"/api/communities/{w.Community}/task-settings", body, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var group = await GroupAsync(w.Moderator, w.Group);
        (await w.Consultant.Client.PutAsJsonAsync($"/api/groups/{w.Group}/settings", new { version = group.Version, tasks = body }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await w.Moderator.Client.PutAsJsonAsync($"/api/groups/{w.Group}/settings", new { version = group.Version, tasks = body }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindCommunityAsync(w.Community, Ct)).Should().BeEquivalentTo(new { TaskStrategy = (AssignmentStrategy?)AssignmentStrategy.Moderated, TaskTimeoutHours = (int?)12, TaskMaxAttempts = (int?)2 });
    }

    // AutoAssign is stored and read (S4); since TASK1b it proposes a published case to a consultant (the rules are tested in AutoAssignTests).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AutoAssign_IsStored_AndProposesOnPublication()
    {
        var w = await WorldAsync(AssignmentStrategy.AutoAssign);
        (await GroupSettingsAsync(w.Moderator, w.Group)).EffectiveStrategy.Should().Be("AutoAssign");

        var created = await w.Owner.Client.PostAsJsonAsync($"/api/groups/{w.Group}/cases", new { title = "Fresh case" }, Ct);
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!;
        (await w.Owner.Client.PostAsJsonAsync($"/api/cases/{body["id"]!.GetValue<Guid>()}/publish", new { version = body["version"]!.GetValue<int>() }, Ct)).EnsureSuccessStatusCode();

        (await TasksOfAsync(body["id"]!.GetValue<Guid>())).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Mode = TaskMode.Auto, State = TaskState.Proposed });
    }

    // ---- X: cleanup ----

    // X1: a deleted case takes its tasks along; a deleted assignee takes theirs; a deleted assigner leaves the task with no assigner (no orphan, no crash,
    // the lists and the case page still work). A group with cases cannot be deleted at all (cases restrict), so a group never has orphaned tasks.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cleanup_DeletedCase_Assignee_Assigner_LeaveNoOrphan_NothingCrashes()
    {
        var w = await WorldAsync(AssignmentStrategy.None);
        var assigner = await ModeratorAsync(w.Group, "gone-assigner");
        var gone = await ConsultantAsync(w.Group, "gone-assignee");
        var keptCase = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct);
        var goneCase = await _factory.CreateCaseAsync(w.Group, w.Owner.Id, CaseState.Published, Ct);
        var byAssigner = (await StartAsync(assigner, keptCase.Id, w.Consultant, direct: true)).Task!.Id;
        var ofGone = (await StartAsync(w.Moderator, w.Case, gone, direct: true)).Task!.Id;
        var ofCase = (await StartAsync(w.Moderator, goneCase.Id, w.Consultant, direct: true)).Task!.Id;

        await _factory.SaveAsync(db => db.Remove(db.Users.Single(u => u.Id == assigner.Id)), Ct);
        (await TaskAsync(byAssigner)).Should().BeEquivalentTo(new { State = TaskState.Accepted, AssignerId = (Guid?)null });
        var mine = await MyTasksAsync(w.Consultant, "inProgress");
        mine.Page.Items.Should().HaveCount(2);
        mine.Page.Items.Single(r => r.Task!.Id == byAssigner).Task!.Assigner.Should().BeNull();
        (await CaseAsync(w.Moderator, keptCase.Id)).Tasks!.Open.Should().ContainSingle();
        await ActAsync(w.Consultant, byAssigner, "complete");
        (await RowsAsync(keptCase.Id, NotificationKind.TaskCompleted)).Should().ContainSingle().Which.OwnerId.Should().Be(w.Owner.Id, "the assigner is gone; the owner is told instead");
        (await TaskAsync(byAssigner)).State.Should().Be(TaskState.Completed);

        await _factory.SaveAsync(db => db.Remove(db.Users.Single(u => u.Id == gone.Id)), Ct);
        (await TasksOfAsync(w.Case)).Should().BeEmpty("the assignee's task went with the assignee");
        (await GroupTasksAsync(w.Moderator, w.Group, "open")).Items.Should().ContainSingle().Which.Task!.Id.Should().Be(ofCase);

        await _factory.SaveAsync(db => db.Remove(db.Cases.Single(c => c.Id == goneCase.Id)), Ct);
        (await TasksOfAsync(goneCase.Id)).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().AnyAsync(t => t.Id == ofCase || t.Id == ofGone, Ct))).Should().BeFalse();
        (await GroupTasksAsync(w.Moderator, w.Group, "open")).Items.Should().BeEmpty();
        (await WaitingCountAsync(w.Consultant)).Should().Be(0);
    }

    // ---- helpers ----

    private Person Of(World w, string who) => who switch
    {
        "Owner" => w.Owner,
        "Moderator" => w.Moderator,
        "Consultant" => w.Consultant,
        "Consultant2" => w.Consultant2,
        "Member" => w.Member,
        "Outsider" => w.Outsider,
        "Admin" => w.Admin,
        "CommunityAdmin" => w.CommunityAdmin,
        _ => throw new ArgumentException(who),
    };

    // The group's strategy is set straight on the row (null: left as the default); the settings tests use the API.
    private async Task<World> WorldAsync(AssignmentStrategy? strategy)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "TASK1a");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var owner = await MemberAsync(group.Id, "owner");
        var moderator = await ModeratorAsync(group.Id, "mod");
        var consultant = await ConsultantAsync(group.Id, "cons");
        var consultant2 = await ConsultantAsync(group.Id, "cons2");
        var member = await MemberAsync(group.Id, "member");
        var outsider = await SignedAsync("outsider");
        var (adminClient, adminAccount) = await _factory.SignedInClientAsync("t1a-admin", Ct, Roles.Admin);
        var communityAdmin = await SignedAsync("cadmin");
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        await K1Scene.SetActiveAsync(_factory, group.Id, CommentType.FinalAssessment, true, Ct);
        await K1Scene.SetActiveAsync(_factory, group.Id, CommentType.FollowUp, true, Ct);
        if (strategy is { } value)
        {
            await _factory.SaveAsync(db => db.Groups.Single(g => g.Id == group.Id).SetTaskSettings(value, null, null, _factory.Time.GetUtcNow()), Ct);
        }

        var @case = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct, title: "Task case");
        return new World(community.Id, group.Id, @case.Id, owner, moderator, consultant, consultant2, member, outsider, new Person(adminClient, adminAccount.Id, adminAccount.UserName), communityAdmin);
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync("t1a-" + prefix, Ct);
        return new Person(client, account.Id, account.UserName);
    }

    private async Task<Person> MemberAsync(Guid group, string prefix)
    {
        var person = await SignedAsync(prefix);
        await _factory.AddGroupMemberAsync(group, person.Id, Ct);
        return person;
    }

    private async Task<Person> ModeratorAsync(Guid group, string prefix)
    {
        var person = await SignedAsync(prefix);
        await _factory.AssignModeratorAsync(group, person.Id, Ct);
        return person;
    }

    // Available as consultant: the row's flag, the profile's opt-in, an effective member (the rule the final assessment already uses).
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

    private async Task<Answer> StartAsync(Person caller, Guid caseId, Person assignee, bool direct, string type = "DiagnosticReview", string? note = null, DateTimeOffset? deadline = null) =>
        await ReadAsync(await caller.Client.PostAsJsonAsync($"/api/cases/{caseId}/tasks", new { type, assigneeId = assignee.Id, direct, note, deadline }, Ct));

    private async Task<Answer> TakeAsync(Person caller, Guid caseId) =>
        await ReadAsync(await caller.Client.PostAsync($"/api/cases/{caseId}/tasks/take", null, Ct));

    private async Task<Answer> RequestFollowUpAsync(Person caller, Guid caseId, string? note = null) =>
        await ReadAsync(await caller.Client.PostAsJsonAsync($"/api/cases/{caseId}/tasks/follow-up", new { note }, Ct));

    private async Task<Answer> ActAsync(Person caller, Guid taskId, string action, string? reason = null) =>
        await ReadAsync(await caller.Client.PostAsJsonAsync($"/api/tasks/{taskId}/{action}", new { reason }, Ct));

    private Task<Answer> CancelAsync(Person caller, Guid taskId) => ActAsync(caller, taskId, "cancel");

    private static async Task<Answer> ReadAsync(HttpResponseMessage response)
    {
        var task = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TaskDto>(JsonOptions, Ct) : null;
        return new Answer(response.StatusCode, response.IsSuccessStatusCode ? null : await response.ProblemCodeAsync(Ct), task);
    }

    private static Task<HttpResponseMessage> CommentAsync(Person person, Guid caseId, string text, string type) =>
        person.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text, type }, Ct);

    private static async Task<CaseDto> CaseAsync(Person person, Guid caseId) =>
        (await person.Client.GetFromJsonAsync<CaseDto>($"/api/cases/{caseId}", JsonOptions, Ct))!;

    private static async Task<int> WaitingCountAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<WaitingTasksDto>("/api/tasks/waiting-count", JsonOptions, Ct))!.Waiting;

    private static async Task<MyTasksDto> MyTasksAsync(Person person, string tab, int page = 1, int pageSize = 25) =>
        (await person.Client.GetFromJsonAsync<MyTasksDto>($"/api/tasks/mine?tab={tab}&page={page}&pageSize={pageSize}", JsonOptions, Ct))!;

    private static async Task<PagedResult<TaskRowDto>> GroupTasksAsync(Person person, Guid group, string view, int page = 1, int pageSize = 25) =>
        (await person.Client.GetFromJsonAsync<PagedResult<TaskRowDto>>($"/api/groups/{group}/tasks?view={view}&page={page}&pageSize={pageSize}", JsonOptions, Ct))!;

    private static async Task<GroupDto> GroupAsync(Person person, Guid group) =>
        (await person.Client.GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;

    private static async Task<TaskSettingsDto> GroupSettingsAsync(Person person, Guid group) => (await GroupAsync(person, group)).Tasks!;

    private static async Task<TaskSettingsDto> SetGroupSettingsAsync(Person person, Guid group, object tasks)
    {
        var current = await GroupAsync(person, group);
        var response = await person.Client.PutAsJsonAsync($"/api/groups/{group}/settings", new { version = current.Version, tasks }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<GroupSettingsDto>(JsonOptions, Ct))!.Tasks;
    }

    private static async Task<IReadOnlyList<NotificationDto>> ListAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<NotificationPageDto>("/api/notifications", JsonOptions, Ct))!.Items;

    private Task<List<TaskAssignment>> TasksOfAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().Where(t => t.CaseId == caseId).OrderBy(t => t.CreatedOn).ThenBy(t => t.Id).ToListAsync(Ct));

    private Task<TaskAssignment> TaskAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().SingleAsync(t => t.Id == id, Ct));

    private Task<List<Notification>> RowsAsync(Guid caseId, NotificationKind? kind = null) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId && (kind == null || n.Kind == kind)).OrderBy(n => n.CreatedOn).ThenBy(n => n.Id).ToListAsync(Ct));

    // A task in the given state, written straight through the entity and its table (a test sets up what it checks).
    private async Task<Guid> SeedAsync(World w, TaskState state, TaskType type = TaskType.DiagnosticReview, Person? assignee = null)
    {
        var now = _factory.Time.GetUtcNow();
        var who = assignee ?? w.Consultant;
        var task = TaskAssignment.Propose(Guid.CreateVersion7(), w.Case, type, who.Id, w.Moderator.Id, null, null, now);
        switch (state)
        {
            case TaskState.Accepted:
                task.Apply(TaskAction.Accept, who.Id, null, now);
                break;
            case TaskState.Completed:
                task.Apply(TaskAction.Accept, who.Id, null, now);
                task.Apply(TaskAction.Complete, who.Id, null, now);
                break;
            case TaskState.Declined:
                task.Apply(TaskAction.Decline, who.Id, null, now);
                break;
            case TaskState.Expired:
                task.Apply(TaskAction.Expire, null, null, now);
                break;
            case TaskState.Returned:
                task.Apply(TaskAction.Accept, who.Id, null, now);
                task.Apply(TaskAction.Return, who.Id, "seeded", now);
                break;
            case TaskState.Cancelled:
                task.Apply(TaskAction.Cancel, w.Moderator.Id, null, now);
                break;
        }

        await _factory.SaveAsync(db => db.TaskAssignments.Add(task), Ct);
        return task.Id;
    }

    private static async Task<string> Problem(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem.Remove("traceId");
        problem.Remove("instance");
        return problem.ToJsonString();
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteTaskAssignmentTests(SqliteApiFactory factory) : TaskAssignmentTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresTaskAssignmentTests(PostgresApiFactory factory) : TaskAssignmentTests(factory), IClassFixture<PostgresApiFactory>;
