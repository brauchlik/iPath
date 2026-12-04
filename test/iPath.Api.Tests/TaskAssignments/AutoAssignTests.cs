using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Domain.Cases;
using iPath.Application.Abstractions;
using iPath.Application.Groups;
using iPath.Application.TaskAssignments;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using iPath.Infrastructure.TaskAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.TaskAssignments;

// TASK1b, driven from the rule tables in the TASK1b report (project archive): R (candidates and ranking), P (on publication), X (the re-run triggers),
// T (the timeout job), N (notifications), S (the group desk's autoStatus). The fake clock drives every deadline; the hourly timer is left out of the
// test host (ApiFactory) and the job is run by hand, except in the one test that puts the timer back. Each test makes its own community and group.
public abstract class AutoAssignTests(ApiFactory factory) : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<Guid> _groups = [];

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record Scene(Guid Group, Person Owner, Person Moderator, Person Moderator2);

    // The class shares one database and one fake clock: a task a test leaves open would be expired (and chased) by the job run of a later test. Each test
    // closes what it left open, so a run of the job sees only its own tasks.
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

    // ---- R: candidates and ranking ----

    // R1 to R9 in one walk: each decline takes the next candidate (the earlier assignee is out for this case), so the order of the assignees across the
    // attempts is the ranking. Candidates: two specialists for C34 (one with a task already open), a specialist for another region (never a candidate),
    // five generalists (never assigned, one assigned earlier, one with two open tasks). Never: the owner (a matching specialist), a banned and a locked
    // consultant, a member without the row's flag, a consultant whose profile opt-in is off, a moderator without the flag. When the list is used up
    // (seven attempts, the limit is 20) the moderators hear it once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ranking_SpecialistsFirst_ThenWorkload_RoundRobin_AndId_ExcludedPeopleNever_ListExhaustedTellsModeratorsOnce()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign, maxAttempts: 20);
        var specialist1 = await ConsultantAsync(s.Group, "spec1", "C34");
        var specialist2 = await ConsultantAsync(s.Group, "spec2", "C34");
        var otherRegion = await ConsultantAsync(s.Group, "other", "C18");
        var generalists = new List<Person>();
        for (var i = 1; i <= 5; i++)
        {
            generalists.Add(await ConsultantAsync(s.Group, $"gen{i}"));
        }

        // The owner matches too, but never gets their own case.
        await MakeConsultantAsync(s.Group, s.Owner, "C34");
        var banned = await ConsultantAsync(s.Group, "banned");
        await _factory.MakeUnableToActAsync(banned.Id, UnableToAct.Banned);
        var locked = await ConsultantAsync(s.Group, "locked", "C34");
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);
        var noFlag = await MemberAsync(s.Group, "noflag");
        await SetOptInAsync(noFlag.Id, true);
        var optOut = await ConsultantAsync(s.Group, "optout");
        await SetOptInAsync(optOut.Id, false);
        await SetOptInAsync(s.Moderator.Id, true);

        // Workload and round robin: specialist2 has one open task, generalist 5 has two, generalist 2 had a task (finished) earlier.
        await SeedAsync(s, specialist2.Id, TaskState.Accepted);
        await SeedAsync(s, generalists[4].Id, TaskState.Accepted);
        await SeedAsync(s, generalists[4].Id, TaskState.Proposed);
        await SeedAsync(s, generalists[1].Id, TaskState.Completed);
        _factory.Time.Advance(TimeSpan.FromHours(1));

        var neverAssigned = new[] { generalists[0], generalists[2], generalists[3] }.OrderBy(p => p.Id).ToList();
        var expected = new List<Person> { specialist1, specialist2 };
        expected.AddRange(neverAssigned);
        expected.Add(generalists[1]);
        expected.Add(generalists[4]);
        var everyone = new[] { specialist1, specialist2, otherRegion, s.Owner, banned, locked, noFlag, optOut, s.Moderator }.Concat(generalists).ToDictionary(p => p.Id);

        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var seen = new List<Guid>();
        for (var attempt = 1; attempt <= expected.Count; attempt++)
        {
            var open = (await TasksOfAsync(caseId)).Single(t => t.IsOpen);
            open.AssigneeId.Should().Be(expected[attempt - 1].Id, $"attempt {attempt}");
            open.Attempt.Should().Be(attempt);
            open.Should().BeEquivalentTo(new { Mode = TaskMode.Auto, State = TaskState.Proposed, AssignerId = (Guid?)null, Type = TaskType.DiagnosticReview });
            seen.Add(open.AssigneeId);
            (await ActAsync(everyone[open.AssigneeId], open.Id, "decline")).Should().Be(HttpStatusCode.OK);
        }

        (await TasksOfAsync(caseId)).Should().HaveCount(expected.Count, "no task past the last candidate");
        (await TasksOfAsync(caseId)).Should().OnlyContain(t => !t.IsOpen);
        seen.Should().OnlyHaveUniqueItems();
        var unassigned = await RowsAsync(caseId, NotificationKind.TaskUnassigned);
        unassigned.Select(n => n.OwnerId).Should().BeEquivalentTo([s.Moderator.Id, s.Moderator2.Id], "every moderator once, nobody else");
        unassigned.Should().OnlyContain(n => n.ActorId == null && n.Subject == "task.unassigned");

        var row = (await GroupTasksAsync(s.Moderator, s.Group, "unassigned")).Items.Single(r => r.Case.CaseId == caseId);
        row.AutoStatus.Should().Be(AutoStatus.Exhausted);
        row.Attempts.Should().Be(expected.Count);
    }

    // R3, R4, R5: who matches. A filter matches a case whose body site equals one of its codes or lies below one (the notification filter's matcher); a
    // person with no filter is a generalist and follows the matching specialists; a case without a body site goes to generalists only.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("C34", "C34.1", true)]
    [InlineData("C34.1", "C34.1", true)]
    [InlineData("C34.1", "C34", false)]
    [InlineData("C18", "C34.1", false)]
    [InlineData("C34", null, false)]
    public async Task Ranking_BodySiteMatch_DecidesWhoComesFirst(string filter, string? site, bool specialistFirst)
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign);
        var specialist = await ConsultantAsync(s.Group, "spec", filter);
        var generalist = await ConsultantAsync(s.Group, "gen");

        var caseId = await PublishAsync(s.Owner, s.Group, site);

        (await TasksOfAsync(caseId)).Single().AssigneeId.Should().Be(specialistFirst ? specialist.Id : generalist.Id);

        // A specialist whose filter does not match is no candidate at all, not even last.
        if (!specialistFirst)
        {
            var open = (await TasksOfAsync(caseId)).Single();
            await ActAsync(generalist, open.Id, "decline");
            (await TasksOfAsync(caseId)).Should().ContainSingle("the specialist of another region is not a candidate after the generalist");
            (await RowsAsync(caseId, NotificationKind.TaskUnassigned)).Should().HaveCount(2);
        }
    }

    // ---- P: on first publication ----

    // P1, P2, P3: under AutoAssign the first publication makes one Proposed task (mode Auto, no assigner, attempt 1, deadline = now + the group's timeout)
    // and tells the assignee (TaskProposed, no actor); every other strategy makes none; a second publish call makes no second task.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AssignmentStrategy.None, false)]
    [InlineData(AssignmentStrategy.SelfService, false)]
    [InlineData(AssignmentStrategy.AutoAssign, true)]
    [InlineData(AssignmentStrategy.Moderated, false)]
    [InlineData(AssignmentStrategy.SelfOrModerated, false)]
    public async Task Publish_ProposesOnlyUnderAutoAssign_OnceWithDeadlineAndNotice(AssignmentStrategy strategy, bool proposes)
    {
        var s = await SceneAsync(strategy, timeoutHours: 5);
        var consultant = await ConsultantAsync(s.Group, "cons");
        var before = _factory.Time.GetUtcNow();

        var caseId = await PublishAsync(s.Owner, s.Group, "C44.6");

        var tasks = await TasksOfAsync(caseId);
        if (!proposes)
        {
            tasks.Should().BeEmpty();
            (await RowsAsync(caseId)).Select(n => n.Kind).Should().NotContain([NotificationKind.TaskProposed, NotificationKind.TaskUnassigned]);
            return;
        }

        var task = tasks.Single();
        task.Should().BeEquivalentTo(new { Mode = TaskMode.Auto, State = TaskState.Proposed, AssigneeId = consultant.Id, AssignerId = (Guid?)null, Attempt = 1, Type = TaskType.DiagnosticReview });
        task.DeadlineOn.Should().Be(before.AddHours(5));
        var notices = await RowsAsync(caseId, NotificationKind.TaskProposed);
        notices.Should().ContainSingle().Which.Should().BeEquivalentTo(new { OwnerId = consultant.Id, ActorId = (Guid?)null, Subject = "task.proposed" });
        (await WaitingCountAsync(consultant)).Should().Be(1);
        (await GroupTasksAsync(s.Moderator, s.Group, "open")).Items.Single().AutoStatus.Should().Be(AutoStatus.Waiting);

        // A second publish call changes nothing (the case is published; and the open task could not be doubled anyway).
        var again = await s.Owner.Client.PostAsJsonAsync($"/api/cases/{caseId}/publish", new { version = await CaseVersionAsync(caseId) }, Ct);
        again.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError);
        (await TasksOfAsync(caseId)).Should().ContainSingle();
    }

    // P4: no candidate at all: the case is published, no task is made, every moderator is told at once (once), and the group's desk shows it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_WithNoCandidate_TellsEveryModeratorOnce_AndTheDeskSaysNoCandidate()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign);
        await ConsultantAsync(s.Group, "elsewhere", "C18"); // a specialist of another region is no candidate for this case
        await MemberAsync(s.Group, "plain");

        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");

        (await TasksOfAsync(caseId)).Should().BeEmpty();
        var rows = await RowsAsync(caseId, NotificationKind.TaskUnassigned);
        rows.Select(n => n.OwnerId).Should().BeEquivalentTo([s.Moderator.Id, s.Moderator2.Id]);
        (await GroupTasksAsync(s.Moderator, s.Group, "unassigned")).Items.Single(r => r.Case.CaseId == caseId).AutoStatus.Should().Be(AutoStatus.NoCandidate);
        (await GroupTasksAsync(s.Moderator, s.Group, "open")).Items.Should().BeEmpty();

        // Nothing is repeated later: the job finds nothing and writes nothing.
        _factory.Time.Advance(TimeSpan.FromHours(100));
        (await RunJobAsync()).Should().Be(0);
        (await RowsAsync(caseId, NotificationKind.TaskUnassigned)).Should().HaveCount(2);
    }

    // P5: a publish never fails because the assignment fails (the ranking's own read throws): the case is published, the case notices stand, no task is
    // made. The same for a decline: it stands although the next candidate cannot be found.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AssignmentFailing_NeverFailsThePublication_OrTheDecline()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign);
        var people = new[] { await ConsultantAsync(s.Group, "first"), await ConsultantAsync(s.Group, "second") }.ToDictionary(p => p.Id);

        using (_factory.Faults.ArmQueryFault(WorkloadRead, () => new InvalidOperationException("Simulated read failure")))
        {
            var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");

            (await CaseStateAsync(caseId)).Should().Be(CaseState.Published);
            (await TasksOfAsync(caseId)).Should().BeEmpty();
            (await RowsAsync(caseId, NotificationKind.CaseNew)).Should().NotBeEmpty("the existing publication notices are written as before");
        }

        var second = await PublishAsync(s.Owner, s.Group, "C34.1");
        var open = (await TasksOfAsync(second)).Single();
        using (_factory.Faults.ArmQueryFault(WorkloadRead, () => new InvalidOperationException("Simulated read failure")))
        {
            (await ActAsync(people[open.AssigneeId], open.Id, "decline")).Should().Be(HttpStatusCode.OK);
        }

        (await TasksOfAsync(second)).Should().ContainSingle().Which.State.Should().Be(TaskState.Declined);
    }

    // ---- X: the re-run triggers ----

    // X1 to X4: a decline, a return and an expiry each run the ranking again with attempt + 1 and the earlier assignee out. At max attempts (3) the
    // list stops, the moderators are told once (besides the decline, return and expiry notices they already get) and the case is unassigned.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeclineReturnExpiry_RunTheRankingAgain_StopAtMaxAttempts_ModeratorsToldOnce()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign, timeoutHours: 2, maxAttempts: 3);
        var people = new Dictionary<Guid, Person>();
        for (var i = 0; i < 4; i++)
        {
            var person = await ConsultantAsync(s.Group, $"c{i}");
            people[person.Id] = person;
        }

        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var first = (await TasksOfAsync(caseId)).Single();
        first.Attempt.Should().Be(1);
        (await ActAsync(people[first.AssigneeId], first.Id, "decline")).Should().Be(HttpStatusCode.OK);

        var second = (await TasksOfAsync(caseId)).Single(t => t.IsOpen);
        second.Should().BeEquivalentTo(new { Attempt = 2, Mode = TaskMode.Auto, State = TaskState.Proposed });
        second.AssigneeId.Should().NotBe(first.AssigneeId);
        (await ActAsync(people[second.AssigneeId], second.Id, "accept")).Should().Be(HttpStatusCode.OK);
        (await ActAsync(people[second.AssigneeId], second.Id, "return", "not my field")).Should().Be(HttpStatusCode.OK);

        var third = (await TasksOfAsync(caseId)).Single(t => t.IsOpen);
        third.Attempt.Should().Be(3);
        new[] { first.AssigneeId, second.AssigneeId }.Should().NotContain(third.AssigneeId);
        (await RowsAsync(caseId, NotificationKind.TaskUnassigned)).Should().BeEmpty("a candidate was left until now");

        _factory.Time.Advance(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(1));
        (await RunJobAsync()).Should().Be(1);

        var tasks = await TasksOfAsync(caseId);
        tasks.Should().HaveCount(3, "the fourth candidate is never tried: the limit is three attempts");
        tasks.Select(t => t.State).Should().Equal(TaskState.Declined, TaskState.Returned, TaskState.Expired);
        foreach (var moderator in new[] { s.Moderator, s.Moderator2 })
        {
            var mine = (await RowsAsync(caseId)).Where(n => n.OwnerId == moderator.Id).Select(n => n.Kind).ToList();
            mine.Count(k => k == NotificationKind.TaskDeclined).Should().Be(1);
            mine.Count(k => k == NotificationKind.TaskReturned).Should().Be(1);
            mine.Count(k => k == NotificationKind.TaskExpired).Should().Be(1);
            mine.Count(k => k == NotificationKind.TaskUnassigned).Should().Be(1, "told once that the attempts are used up");
        }

        var row = (await GroupTasksAsync(s.Moderator, s.Group, "unassigned")).Items.Single(r => r.Case.CaseId == caseId);
        row.Should().BeEquivalentTo(new { AutoStatus = AutoStatus.Exhausted, Attempts = 3, LastState = (TaskState?)TaskState.Expired });
        (await RunJobAsync()).Should().Be(0);
        (await RowsAsync(caseId, NotificationKind.TaskUnassigned)).Should().HaveCount(2);
    }

    // X5: a moderator's proposal that is declined starts the next automatic proposal only under AutoAssign; under another strategy nothing is proposed.
    // A task a moderator decided on (direct) that is returned never does: a moderator decides again.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AssignmentStrategy.AutoAssign, true)]
    [InlineData(AssignmentStrategy.Moderated, false)]
    public async Task ModeratorProposal_Declined_StartsAutomaticAssignment_OnlyUnderAutoAssign(AssignmentStrategy strategy, bool continues)
    {
        var s = await SceneAsync(strategy);
        var first = await ConsultantAsync(s.Group, "c1");
        var second = await ConsultantAsync(s.Group, "c2");
        var caseId = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;

        (await StartAsync(s.Moderator, caseId, first, direct: false)).Should().Be(HttpStatusCode.Created);
        var proposal = (await TasksOfAsync(caseId)).Single();
        proposal.Mode.Should().Be(TaskMode.Moderator);
        (await ActAsync(first, proposal.Id, "decline")).Should().Be(HttpStatusCode.OK);

        var tasks = await TasksOfAsync(caseId);
        if (!continues)
        {
            tasks.Should().ContainSingle();
            return;
        }

        tasks.Should().HaveCount(2);
        var next = tasks.Single(t => t.IsOpen);
        next.Should().BeEquivalentTo(new { Mode = TaskMode.Auto, Attempt = 2, AssigneeId = second.Id, AssignerId = (Guid?)null });
        (await RowsAsync(caseId, NotificationKind.TaskDeclined)).Should().ContainSingle().Which.OwnerId.Should().Be(s.Moderator.Id, "the moderator who proposed is told");

        // A direct assignment that is returned does not start the automatic assignment.
        var other = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        (await StartAsync(s.Moderator, other, first, direct: true)).Should().Be(HttpStatusCode.Created);
        var direct = (await TasksOfAsync(other)).Single();
        (await ActAsync(first, direct.Id, "return", "no time")).Should().Be(HttpStatusCode.OK);
        (await TasksOfAsync(other)).Should().ContainSingle().Which.State.Should().Be(TaskState.Returned);
    }

    // ---- T: the timeout job ----

    // T1 to T5: a proposal expires only after its deadline; the state change, the notice and the next proposal come in one save; a second run (or a run on
    // a freshly started job object, as after a restart) does nothing twice; an accepted task never expires; a moderator's proposal without a deadline never
    // does either; one with a deadline expires and tells the moderator who proposed it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_ExpiresAfterTheDeadlineOnly_OnceAndWithoutRepeats_AcceptedAndDeadlineless_NeverLapse()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign, timeoutHours: 2, maxAttempts: 5);
        var first = await ConsultantAsync(s.Group, "c1");
        var second = await ConsultantAsync(s.Group, "c2");
        var byId = new[] { first, second }.ToDictionary(p => p.Id);
        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var task = (await TasksOfAsync(caseId)).Single();
        var deadline = task.DeadlineOn!.Value;

        _factory.Time.SetUtcNow(deadline - TimeSpan.FromMinutes(1));
        (await RunJobAsync()).Should().Be(0);
        (await TaskAsync(task.Id)).State.Should().Be(TaskState.Proposed);

        _factory.Time.SetUtcNow(deadline + TimeSpan.FromMinutes(1));
        (await RunJobAsync()).Should().Be(1);
        (await RunJobAsync()).Should().Be(0, "a second run does nothing");
        (await RunJobAsync(fresh: true)).Should().Be(0, "a restarted job does nothing either");

        var tasks = await TasksOfAsync(caseId);
        tasks.Should().HaveCount(2);
        (await TaskAsync(task.Id)).Should().BeEquivalentTo(new { State = TaskState.Expired, ClosedById = (Guid?)null });
        var next = tasks.Single(t => t.IsOpen);
        next.Should().BeEquivalentTo(new { Attempt = 2, Mode = TaskMode.Auto });
        next.AssigneeId.Should().NotBe(task.AssigneeId);
        next.DeadlineOn.Should().Be(_factory.Time.GetUtcNow().AddHours(2));
        (await RowsAsync(caseId, NotificationKind.TaskExpired)).Select(n => n.OwnerId).Should().BeEquivalentTo([s.Moderator.Id, s.Moderator2.Id]);
        (await RowsAsync(caseId, NotificationKind.TaskExpired)).Should().OnlyContain(n => n.ActorId == null);
        (await RowsAsync(caseId, NotificationKind.TaskProposed)).Should().HaveCount(2);

        // An accepted task never expires, whatever the clock says.
        (await ActAsync(byId[next.AssigneeId], next.Id, "accept")).Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(TimeSpan.FromHours(500));
        (await RunJobAsync()).Should().Be(0);
        (await TaskAsync(next.Id)).State.Should().Be(TaskState.Accepted);

        // A moderator's proposal without a deadline never lapses; with one it lapses, tells the moderator who proposed it, and (not AutoAssign here) proposes nobody.
        await SetStrategyAsync(s.Group, AssignmentStrategy.Moderated);
        var plain = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        var timed = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db =>
        {
            db.TaskAssignments.Add(TaskAssignment.Propose(Guid.CreateVersion7(), plain, TaskType.DiagnosticReview, first.Id, s.Moderator.Id, null, null, now));
            db.TaskAssignments.Add(TaskAssignment.Propose(Guid.CreateVersion7(), timed, TaskType.DiagnosticReview, second.Id, s.Moderator.Id, null, now.AddHours(3), now));
        }, Ct);
        _factory.Time.Advance(TimeSpan.FromHours(4));
        (await RunJobAsync()).Should().Be(1);
        (await TasksOfAsync(plain)).Single().State.Should().Be(TaskState.Proposed);
        (await TasksOfAsync(timed)).Should().ContainSingle().Which.State.Should().Be(TaskState.Expired, "no automatic task under Moderated");
        (await RowsAsync(timed, NotificationKind.TaskExpired)).Should().ContainSingle().Which.OwnerId.Should().Be(s.Moderator.Id, "the assigner, not every moderator");
    }

    // T6, T7: a run that fails halfway saves nothing (state, notices and next proposal stand or fall together); the next run does all of it, once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_AFailedRun_SavesNothing_TheNextRunDoesItAllOnce()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign, timeoutHours: 1, maxAttempts: 5);
        await ConsultantAsync(s.Group, "c1");
        await ConsultantAsync(s.Group, "c2");
        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var task = (await TasksOfAsync(caseId)).Single();
        _factory.Time.Advance(TimeSpan.FromHours(2));

        using (_factory.Faults.ArmQueryFault(WorkloadRead, () => new InvalidOperationException("Simulated read failure")))
        {
            (await RunJobAsync()).Should().Be(0, "the failed task is left for the next run");
        }

        (await TasksOfAsync(caseId)).Should().ContainSingle().Which.State.Should().Be(TaskState.Proposed, "nothing of the failed run was saved");
        (await RowsAsync(caseId, NotificationKind.TaskExpired)).Should().BeEmpty();

        (await RunJobAsync()).Should().Be(1);
        (await RunJobAsync()).Should().Be(0);
        var tasks = await TasksOfAsync(caseId);
        tasks.Should().HaveCount(2);
        (await TaskAsync(task.Id)).State.Should().Be(TaskState.Expired);
        (await RowsAsync(caseId, NotificationKind.TaskExpired)).Should().HaveCount(2);
    }

    // T8, S1: changing the strategy touches no open task: the open proposal stays; if it lapses later the state changes, but under another strategy no
    // automatic task follows.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StrategyChange_LeavesOpenTasks_AndNoAutomaticTaskFollowsUnderAnotherStrategy()
    {
        var s = await SceneAsync(AssignmentStrategy.AutoAssign, timeoutHours: 1);
        await ConsultantAsync(s.Group, "c1");
        await ConsultantAsync(s.Group, "c2");
        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var task = (await TasksOfAsync(caseId)).Single();

        await SetStrategyAsync(s.Group, AssignmentStrategy.None);
        (await TaskAsync(task.Id)).State.Should().Be(TaskState.Proposed);

        _factory.Time.Advance(TimeSpan.FromHours(2));
        (await RunJobAsync()).Should().Be(1);
        (await TasksOfAsync(caseId)).Should().ContainSingle().Which.State.Should().Be(TaskState.Expired);
        (await RowsAsync(caseId, NotificationKind.TaskUnassigned)).Should().BeEmpty("the strategy is not AutoAssign: nobody is chased");
        (await GroupTasksAsync(s.Moderator, s.Group, "unassigned")).Items.Single(r => r.Case.CaseId == caseId).AutoStatus.Should().Be(AutoStatus.None);
    }

    // T9: the hourly timer runs the job by itself when the clock passes the hour (the one test with the timer in the host).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Timer_RunsTheJob_WhenTheClockPassesTheHour()
    {
        await using var own = new SqliteApiFactory { ExtraServices = services => services.AddHostedService<TaskTimeoutHost>() };
        await own.InitializeAsync();
        own.SkipIfUnavailable();
        _ = own.Services;
        var s = await SceneAsync(own, AssignmentStrategy.AutoAssign, timeoutHours: 1, maxAttempts: 1);
        await ConsultantAsync(own, s.Group, "c1");
        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        var task = (await own.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().Where(t => t.CaseId == caseId).ToListAsync(Ct))).Single();

        TaskState? state = null;
        for (var round = 0; round < 4 && state != TaskState.Expired; round++)
        {
            own.Time.Advance(TimeSpan.FromMinutes(61));
            for (var wait = 0; wait < 50 && state != TaskState.Expired; wait++)
            {
                await Task.Delay(100, Ct);
                state = (await own.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().SingleAsync(t => t.Id == task.Id, Ct))).State;
            }
        }

        state.Should().Be(TaskState.Expired);
    }

    // ---- N: TaskCancelled (TASK1a question 3) ----

    // N7: a moderator cancels a proposed or an accepted task: the assignee is told (TaskCancelled), never the actor (a moderator cancelling a task that
    // is their own), never somebody who can no longer act.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cancel_TellsTheAssignee_NeverTheActor()
    {
        var s = await SceneAsync(AssignmentStrategy.Moderated);
        var consultant = await ConsultantAsync(s.Group, "c1");
        var consultant2 = await ConsultantAsync(s.Group, "c2");
        await MakeConsultantAsync(s.Group, s.Moderator, null);

        var proposed = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        (await StartAsync(s.Moderator, proposed, consultant, direct: false)).Should().Be(HttpStatusCode.Created);
        var task = (await TasksOfAsync(proposed)).Single();
        (await ActAsync(s.Moderator2, task.Id, "cancel")).Should().Be(HttpStatusCode.OK);
        (await RowsAsync(proposed, NotificationKind.TaskCancelled)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { OwnerId = consultant.Id, ActorId = (Guid?)s.Moderator2.Id, Subject = "task.cancelled" });

        var accepted = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        (await StartAsync(s.Moderator, accepted, consultant2, direct: true)).Should().Be(HttpStatusCode.Created);
        (await ActAsync(s.Moderator, (await TasksOfAsync(accepted)).Single().Id, "cancel")).Should().Be(HttpStatusCode.OK);
        (await RowsAsync(accepted, NotificationKind.TaskCancelled)).Should().ContainSingle().Which.OwnerId.Should().Be(consultant2.Id);

        var own = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        (await StartAsync(s.Moderator2, own, s.Moderator, direct: true)).Should().Be(HttpStatusCode.Created);
        (await ActAsync(s.Moderator, (await TasksOfAsync(own)).Single().Id, "cancel")).Should().Be(HttpStatusCode.OK);
        (await RowsAsync(own, NotificationKind.TaskCancelled)).Should().BeEmpty("a moderator who cancels their own task is the actor");

        var gone = (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id;
        (await StartAsync(s.Moderator, gone, consultant, direct: true)).Should().Be(HttpStatusCode.Created);
        await _factory.MakeUnableToActAsync(consultant.Id, UnableToAct.Banned);
        (await ActAsync(s.Moderator, (await TasksOfAsync(gone)).Single().Id, "cancel")).Should().Be(HttpStatusCode.OK);
        (await RowsAsync(gone, NotificationKind.TaskCancelled)).Should().BeEmpty("a person who cannot act is not told");
    }

    // ---- S: bounded reads ----

    // R10: the ranking reads the group's candidates in a bounded number of queries: the same number for 2 and for 14 consultants (counted on the SQL
    // text of a publish, on a host of its own: the reads of the task and profile tables).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ranking_ReadsAreBounded_WhateverTheNumberOfCandidates()
    {
        var counter = new ReadCounter();
        await using var own = new SqliteApiFactory { ExtraServices = services => services.AddSingleton<IInterceptor>(counter) };
        await own.InitializeAsync();
        own.SkipIfUnavailable();
        _ = own.Services;

        var small = await PublishCountAsync(own, counter, 2);
        var large = await PublishCountAsync(own, counter, 14);

        small.Should().BeGreaterThan(0);
        large.Should().Be(small, "no read per candidate");
    }

    private static async Task<int> PublishCountAsync(ApiFactory host, ReadCounter counter, int consultants)
    {
        var s = await SceneAsync(host, AssignmentStrategy.AutoAssign);
        for (var i = 0; i < consultants; i++)
        {
            await ConsultantAsync(host, s.Group, $"cnt{consultants}-{i}", i % 2 == 0 ? "C34" : "C18");
        }

        var created = await s.Owner.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title = "Counted", bodySiteCode = "C34.1" }, Ct);
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!;
        var before = counter.Count;
        (await s.Owner.Client.PostAsJsonAsync($"/api/cases/{body["id"]!.GetValue<Guid>()}/publish", new { version = body["version"]!.GetValue<int>() }, Ct)).EnsureSuccessStatusCode();
        return counter.Count - before;
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Note(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Note(command);
            return ValueTask.FromResult(result);
        }

        // The reads of the tables the ranking reads (the tasks, the profiles): the other reads of a publication (the live signal of each notice, say) are not its.
        private void Note(DbCommand command)
        {
            if (command.CommandText.Contains("TaskAssignments", StringComparison.OrdinalIgnoreCase) || command.CommandText.Contains("task_assignments", StringComparison.Ordinal)
                || command.CommandText.Contains("UserProfiles", StringComparison.OrdinalIgnoreCase) || command.CommandText.Contains("user_profiles", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }
        }
    }

    // ---- TASK1d: the candidate list of the assign dialog, and the returner who may not take the case again ----

    // GET /api/cases/{id}/task-candidates: the ranking of the automatic assignment (specialists, generalists by workload) then the people it never picks
    // (other region, a moderator without the flag), then the excluded ones with their reason (owner, open task, an earlier decliner). A manager only:
    // a member 403, someone who does not see the case 404.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_RankedAsTheAutomaticAssignment_WithMatchWorkloadAndExclusions_ManagerOnly()
    {
        var s = await SceneAsync(AssignmentStrategy.SelfOrModerated, maxAttempts: 20);
        var specialist = await ConsultantAsync(s.Group, "spec", "C34");
        var generalistIdle = await ConsultantAsync(s.Group, "gen-idle");
        var generalistBusy = await ConsultantAsync(s.Group, "gen-busy");
        var otherRegion = await ConsultantAsync(s.Group, "other", "C18");
        var decliner = await ConsultantAsync(s.Group, "decl");
        var plainMember = await MemberAsync(s.Group, "plain");
        await MakeConsultantAsync(s.Group, s.Owner, "C34");
        await SeedAsync(s, generalistBusy.Id, TaskState.Accepted);

        var caseId = await PublishAsync(s.Owner, s.Group, "C34.1");
        (await StartAsync(s.Moderator, caseId, decliner, direct: false)).Should().Be(HttpStatusCode.Created);
        var proposed = (await TasksOfAsync(caseId)).Single();
        (await ActAsync(decliner, proposed.Id, "decline")).Should().Be(HttpStatusCode.OK);

        var list = await CandidatesAsync(s.Moderator, caseId);
        list.Select(c => (c.UserId, c.Match, c.Excluded)).Should().Equal(
            (specialist.Id, "specialist", null),
            (generalistIdle.Id, "generalist", null),
            (generalistBusy.Id, "generalist", null),
            (otherRegion.Id, "other", null),
            (s.Moderator.Id, "moderator", null),
            (s.Moderator2.Id, "moderator", null),
            (s.Owner.Id, "specialist", "owner"),
            (decliner.Id, "generalist", "declined"));
        list.Single(c => c.UserId == generalistBusy.Id).OpenReviewTasks.Should().Be(1);
        list.Single(c => c.UserId == generalistIdle.Id).OpenReviewTasks.Should().Be(0);
        list.Single(c => c.UserId == generalistBusy.Id).LastGivenOn.Should().NotBeNull();
        list.Single(c => c.UserId == specialist.Id).LastGivenOn.Should().BeNull();
        list.Where(c => c.IsModerator).Select(c => c.UserId).Should().BeEquivalentTo([s.Moderator.Id, s.Moderator2.Id]);
        list.Should().NotContain(c => c.UserId == plainMember.Id);

        // The same ranking code: the automatic assignment of a case of the same kind picks the first of the list's not excluded specialists/generalists.
        // (Not run here: the ranking function is shared, CandidatePool.Describe.) An open task shows as openTask.
        (await StartAsync(s.Moderator, caseId, generalistIdle, direct: false)).Should().Be(HttpStatusCode.Created);
        (await CandidatesAsync(s.Moderator, caseId)).Single(c => c.UserId == generalistIdle.Id).Excluded.Should().Be("openTask");

        (await specialist.Client.GetAsync($"/api/cases/{caseId}/task-candidates", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (stranger, _) = await _factory.SignedInClientAsync("t1d-stranger", Ct);
        (await stranger.GetAsync($"/api/cases/{caseId}/task-candidates", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.GetAsync($"/api/cases/{Guid.NewGuid()}/task-candidates", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // The person who returned (or declined, or let expire) the case does not get "Take this case" again: can.take is false, the call is refused with
    // Task.AssigneeNotEligible (the automatic ranking's exclusion); another consultant still may; a moderator can assign the returner by hand.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Take_ReturnerIsNotOfferedTheCaseAgain_ModeratorCanStillAssign()
    {
        var s = await SceneAsync(AssignmentStrategy.SelfService);
        var returner = await ConsultantAsync(s.Group, "ret");
        var other = await ConsultantAsync(s.Group, "oth");
        var caseId = await PublishAsync(s.Owner, s.Group, null);

        (await returner.Client.PostAsync($"/api/cases/{caseId}/tasks/take", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        var task = (await TasksOfAsync(caseId)).Single();
        (await ActAsync(returner, task.Id, "return", "not my field")).Should().Be(HttpStatusCode.OK);

        (await CanTakeAsync(returner, caseId)).Should().BeFalse();
        (await CanTakeAsync(other, caseId)).Should().BeTrue();
        var again = await returner.Client.PostAsync($"/api/cases/{caseId}/tasks/take", null, Ct);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync(Ct)).Should().Contain("Task.AssigneeNotEligible");
        (await TasksOfAsync(caseId)).Should().ContainSingle("nothing was made");

        (await StartAsync(s.Moderator, caseId, returner, direct: true)).Should().Be(HttpStatusCode.Created);
    }

    private static async Task<List<TaskCandidateDto>> CandidatesAsync(Person person, Guid caseId) =>
        (await person.Client.GetFromJsonAsync<TaskCandidatesDto>($"/api/cases/{caseId}/task-candidates", JsonOptions, Ct))!.Candidates.ToList();

    private static async Task<bool> CanTakeAsync(Person person, Guid caseId) =>
        (await person.Client.GetFromJsonAsync<JsonObject>($"/api/cases/{caseId}", JsonOptions, Ct))!["tasks"]!["can"]!["take"]!.GetValue<bool>();

    // ---- helpers ----

    // The ranking's third read (the candidates' workload and last assignment): the one with a MAX over the task table.
    private static bool WorkloadRead(string sql) =>
        (sql.Contains("TaskAssignments", StringComparison.OrdinalIgnoreCase) || sql.Contains("task_assignments", StringComparison.Ordinal)) && sql.Contains("MAX(", StringComparison.OrdinalIgnoreCase);

    private async Task<Scene> SceneAsync(AssignmentStrategy strategy, int timeoutHours = 24, int maxAttempts = 3)
    {
        var scene = await SceneAsync(_factory, strategy, timeoutHours, maxAttempts);
        _groups.Add(scene.Group);
        return scene;
    }

    private static async Task<Scene> SceneAsync(ApiFactory host, AssignmentStrategy strategy, int timeoutHours = 24, int maxAttempts = 3)
    {
        var community = await host.CreateCommunityAsync(Ct, "TASK1b");
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var owner = await MemberAsync(host, group.Id, "owner");
        var moderator = await SignedAsync(host, "mod");
        await host.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        var moderator2 = await SignedAsync(host, "mod2");
        await host.AssignModeratorAsync(group.Id, moderator2.Id, Ct);
        await host.SaveAsync(db => db.Groups.Single(g => g.Id == group.Id).SetTaskSettings(strategy, timeoutHours, maxAttempts, host.Time.GetUtcNow()), Ct);
        return new Scene(group.Id, owner, moderator, moderator2);
    }

    private static async Task<Person> SignedAsync(ApiFactory host, string prefix)
    {
        var (client, account) = await host.SignedInClientAsync("t1b-" + prefix, Ct);
        return new Person(client, account.Id);
    }

    private Task<Person> MemberAsync(Guid group, string prefix) => MemberAsync(_factory, group, prefix);

    private static async Task<Person> MemberAsync(ApiFactory host, Guid group, string prefix)
    {
        var person = await SignedAsync(host, prefix);
        await host.AddGroupMemberAsync(group, person.Id, Ct);
        return person;
    }

    // Available as consultant (the row's flag, the profile's opt-in, an effective member), with the default body-site filter of the profile (none: a generalist).
    private Task<Person> ConsultantAsync(Guid group, string prefix, params string[] filter) => ConsultantAsync(_factory, group, prefix, filter);

    private static async Task<Person> ConsultantAsync(ApiFactory host, Guid group, string prefix, params string[] filter)
    {
        var person = await MemberAsync(host, group, prefix);
        await MakeConsultantAsync(host, group, person, filter);
        return person;
    }

    private Task MakeConsultantAsync(Guid group, Person person, params string[]? filter) => MakeConsultantAsync(_factory, group, person, filter);

    private static async Task MakeConsultantAsync(ApiFactory host, Guid group, Person person, params string[]? filter)
    {
        await K1Scene.SetConsultantRowAsync(host, group, person.Id, Ct);
        await host.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == person.Id);
            profile.Update(profile.ToValues() with { IsConsultant = true });
        }, Ct);
        if (filter is { Length: > 0 })
        {
            (await person.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = filter }, Ct)).EnsureSuccessStatusCode();
        }
    }

    private Task SetOptInAsync(Guid userId, bool on) =>
        _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == userId);
            profile.Update(profile.ToValues() with { IsConsultant = on });
        }, Ct);

    private async Task<Guid> PublishAsync(Person person, Guid group, string? site) => await PublishAsync(_factory, person, group, site);

    private static async Task<Guid> PublishAsync(ApiFactory host, Person person, Guid group, string? site)
    {
        _ = host;
        var created = await person.Client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title = "Auto case", bodySiteCode = site }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        var publish = await person.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        return id;
    }

    private Task<int> CaseVersionAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.Version).SingleAsync(Ct));

    private Task<CaseState> CaseStateAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.State).SingleAsync(Ct));

    private async Task<HttpStatusCode> StartAsync(Person caller, Guid caseId, Person assignee, bool direct, DateTimeOffset? deadline = null) =>
        (await caller.Client.PostAsJsonAsync($"/api/cases/{caseId}/tasks", new { type = "DiagnosticReview", assigneeId = assignee.Id, direct, deadline }, Ct)).StatusCode;

    private async Task<HttpStatusCode> ActAsync(Person caller, Guid taskId, string action, string? reason = null) =>
        (await caller.Client.PostAsJsonAsync($"/api/tasks/{taskId}/{action}", new { reason }, Ct)).StatusCode;

    private static async Task<int> WaitingCountAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<WaitingTasksDto>("/api/tasks/waiting-count", JsonOptions, Ct))!.Waiting;

    private static async Task<PagedResult<TaskRowDto>> GroupTasksAsync(Person person, Guid group, string view) =>
        (await person.Client.GetFromJsonAsync<PagedResult<TaskRowDto>>($"/api/groups/{group}/tasks?view={view}&page=1&pageSize=50", JsonOptions, Ct))!;

    private Task SetStrategyAsync(Guid group, AssignmentStrategy strategy) =>
        _factory.SaveAsync(db => db.Groups.Single(g => g.Id == group).SetTaskSettings(strategy, null, null, _factory.Time.GetUtcNow()), Ct);

    private Task<List<TaskAssignment>> TasksOfAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().Where(t => t.CaseId == caseId).OrderBy(t => t.CreatedOn).ThenBy(t => t.Attempt).ThenBy(t => t.Id).ToListAsync(Ct));

    private Task<TaskAssignment> TaskAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().SingleAsync(t => t.Id == id, Ct));

    private Task<List<Notification>> RowsAsync(Guid caseId, NotificationKind? kind = null) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId && (kind == null || n.Kind == kind)).OrderBy(n => n.CreatedOn).ThenBy(n => n.Id).ToListAsync(Ct));

    // A task of this person on another case of the group, in the given state, written through the entity (a test sets up what it checks).
    private async Task SeedAsync(Scene s, Guid assigneeId, TaskState state)
    {
        var other = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var now = _factory.Time.GetUtcNow();
        var task = TaskAssignment.Propose(Guid.CreateVersion7(), other.Id, TaskType.DiagnosticReview, assigneeId, s.Moderator.Id, null, null, now);
        if (state is TaskState.Accepted or TaskState.Completed)
        {
            task.Apply(TaskAction.Accept, assigneeId, null, now);
        }

        if (state == TaskState.Completed)
        {
            task.Apply(TaskAction.Complete, assigneeId, null, now);
        }

        await _factory.SaveAsync(db => db.TaskAssignments.Add(task), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
    }

    // One run of the job (the singleton, or a new object as after a restart).
    private Task<int> RunJobAsync(bool fresh = false)
    {
        var job = fresh
            ? new TaskTimeoutJob(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _factory.Time, _factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TaskTimeoutJob>>())
            : _factory.Services.GetRequiredService<TaskTimeoutJob>();
        return job.RunOnceAsync(Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAutoAssignTests(SqliteApiFactory factory) : AutoAssignTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAutoAssignTests(PostgresApiFactory factory) : AutoAssignTests(factory), IClassFixture<PostgresApiFactory>;
