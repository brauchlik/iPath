using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;

namespace iPath.Domain.Tests.TaskAssignments;

// TASK1a, rule table T (the state table): every pair of state and action, the allowed ones leading where the table says and every other one
// refused with nothing changed. Plain logic, no host.
public sealed class TaskAssignmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

    // The table as the plan states it (the TASK1 brief (project archive)): the only allowed pairs.
    private static readonly Dictionary<(TaskState, TaskAction), TaskState> Expected = new()
    {
        [(TaskState.Proposed, TaskAction.Accept)] = TaskState.Accepted,
        [(TaskState.Proposed, TaskAction.Decline)] = TaskState.Declined,
        [(TaskState.Proposed, TaskAction.Expire)] = TaskState.Expired,
        [(TaskState.Proposed, TaskAction.Cancel)] = TaskState.Cancelled,
        [(TaskState.Accepted, TaskAction.Complete)] = TaskState.Completed,
        [(TaskState.Accepted, TaskAction.Return)] = TaskState.Returned,
        [(TaskState.Accepted, TaskAction.Cancel)] = TaskState.Cancelled,
    };

    public static TheoryData<TaskState, TaskAction> Pairs()
    {
        var data = new TheoryData<TaskState, TaskAction>();
        foreach (var state in Enum.GetValues<TaskState>())
        {
            foreach (var action in Enum.GetValues<TaskAction>())
            {
                data.Add(state, action);
            }
        }

        return data;
    }

    [Theory(Timeout = 60_000)]
    [MemberData(nameof(Pairs))]
    public void Table_EveryPair_AllowedOnlyWhereThePlanSaysSo(TaskState state, TaskAction action) =>
        TaskTransitions.Next(state, action).Should().Be(Expected.TryGetValue((state, action), out var next) ? next : null);

    [Theory(Timeout = 60_000)]
    [MemberData(nameof(Pairs))]
    public void Apply_EveryPair_ChangesTheStateOnlyThroughTheTable_AndRefusesTheRestUnchanged(TaskState state, TaskAction action)
    {
        var task = InState(state);
        var version = task.Version;

        var result = task.Apply(action, Guid.NewGuid(), "why", Now.AddHours(1));

        if (Expected.TryGetValue((state, action), out var next))
        {
            result.IsSuccess.Should().BeTrue();
            task.State.Should().Be(next);
            task.Version.Should().Be(version + 1);
            task.IsOpen.Should().Be(TaskTransitions.IsOpen(next));
        }
        else
        {
            result.IsFailure.Should().BeTrue();
            result.Error.Code.Should().Be("Task.NotInThisState");
            task.State.Should().Be(state);
            task.Version.Should().Be(version);
            task.ClosedOn.Should().Be(InState(state).ClosedOn);
        }
    }

    [Fact(Timeout = 60_000)]
    public void Closed_Is_Final_NothingLeavesAClosedState()
    {
        foreach (var state in new[] { TaskState.Completed, TaskState.Declined, TaskState.Expired, TaskState.Returned, TaskState.Cancelled })
        {
            TaskTransitions.IsOpen(state).Should().BeFalse();
            TaskTransitions.Allowed(state).Should().BeEmpty();
        }

        TaskTransitions.Allowed(TaskState.Proposed).Should().BeEquivalentTo([TaskAction.Accept, TaskAction.Decline, TaskAction.Expire, TaskAction.Cancel]);
        TaskTransitions.Allowed(TaskState.Accepted).Should().BeEquivalentTo([TaskAction.Complete, TaskAction.Return, TaskAction.Cancel]);
    }

    [Fact(Timeout = 60_000)]
    public void Starts_ProposeWaits_AssignAndTakeStartAccepted_WithAnAuditEventEach()
    {
        var caseId = Guid.NewGuid();
        var person = Guid.NewGuid();
        var moderator = Guid.NewGuid();

        var proposed = TaskAssignment.Propose(Guid.NewGuid(), caseId, TaskType.DiagnosticReview, person, moderator, null, null, Now).Created();
        var assigned = TaskAssignment.Assign(Guid.NewGuid(), caseId, TaskType.DiagnosticReview, person, moderator, null, null, Now).Created();
        var taken = TaskAssignment.Take(Guid.NewGuid(), caseId, TaskType.DiagnosticReview, person, null, Now).Created();

        proposed.Should().BeEquivalentTo(new { State = TaskState.Proposed, Mode = TaskMode.Moderator, AssignerId = moderator, Attempt = 1, AcceptedOn = (DateTimeOffset?)null });
        assigned.Should().BeEquivalentTo(new { State = TaskState.Accepted, Mode = TaskMode.Direct, AssignerId = moderator, AcceptedOn = (DateTimeOffset?)Now });
        taken.Should().BeEquivalentTo(new { State = TaskState.Accepted, Mode = TaskMode.Self, AssignerId = person, AcceptedOn = (DateTimeOffset?)Now });
        new[] { proposed, assigned, taken }.Should().OnlyContain(t => t.DomainEvents.Count == 1 && t.DomainEvents[0] is TaskCreated);
    }

    [Fact(Timeout = 60_000)]
    public void Apply_Closing_StampsWhoAndWhenAndTheReason_Accepting_OnlyTheAcceptedStamp()
    {
        var actor = Guid.NewGuid();
        var task = InState(TaskState.Proposed);

        task.Apply(TaskAction.Accept, actor, null, Now.AddMinutes(5)).IsSuccess.Should().BeTrue();
        task.Should().BeEquivalentTo(new { AcceptedOn = (DateTimeOffset?)Now.AddMinutes(5), ClosedOn = (DateTimeOffset?)null, ClosedById = (Guid?)null, Reason = (string?)null });

        task.Apply(TaskAction.Return, actor, "Not my field", Now.AddMinutes(9)).IsSuccess.Should().BeTrue();
        task.Should().BeEquivalentTo(new { State = TaskState.Returned, ClosedOn = (DateTimeOffset?)Now.AddMinutes(9), ClosedById = (Guid?)actor, Reason = "Not my field" });
        task.DomainEvents.OfType<TaskStateChanged>().Select(e => e.State).Should().Equal(TaskState.Accepted, TaskState.Returned);
    }

    [Fact(Timeout = 60_000)]
    public void Texts_AreCleaned_AndBounded()
    {
        TaskAssignment.CleanReason("  a‮b\r\nc  ").Value.Should().Be("ab\nc");
        TaskAssignment.CleanReason("   ").Value.Should().BeNull();
        TaskAssignment.CleanNote(new string('x', TaskAssignment.TextMaxLength)).IsSuccess.Should().BeTrue();
        TaskAssignment.CleanNote(new string('x', TaskAssignment.TextMaxLength + 1)).Error.Code.Should().Be("Task.NoteInvalid");
        TaskAssignment.CleanReason("a\0b").Error.Code.Should().Be("Task.ReasonInvalid");
    }

    [Fact(Timeout = 60_000)]
    public void Deadline_MustLieInTheFuture_AtMostAYearAhead()
    {
        TaskAssignment.CheckDeadline(null, Now).IsSuccess.Should().BeTrue();
        TaskAssignment.CheckDeadline(Now.AddHours(1), Now).IsSuccess.Should().BeTrue();
        TaskAssignment.CheckDeadline(Now, Now).Error.Code.Should().Be("Task.DeadlineInvalid");
        TaskAssignment.CheckDeadline(Now.AddDays(TaskAssignment.DeadlineMaxDays + 1), Now).Error.Code.Should().Be("Task.DeadlineInvalid");
    }

    // Rule table S: the group's value, else the community's, else the default (None, 24 hours, 3 attempts); checked values only.
    [Fact(Timeout = 60_000)]
    public void Settings_GroupThenCommunityThenDefault()
    {
        TaskSettings.Strategy(null, null).Should().Be(AssignmentStrategy.None);
        TaskSettings.Strategy(null, AssignmentStrategy.Moderated).Should().Be(AssignmentStrategy.Moderated);
        TaskSettings.Strategy(AssignmentStrategy.SelfService, AssignmentStrategy.Moderated).Should().Be(AssignmentStrategy.SelfService);
        TaskSettings.TimeoutHours(null, null).Should().Be(24);
        TaskSettings.TimeoutHours(null, 48).Should().Be(48);
        TaskSettings.TimeoutHours(6, 48).Should().Be(6);
        TaskSettings.MaxAttempts(null, null).Should().Be(3);
        TaskSettings.MaxAttempts(5, 2).Should().Be(5);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null, null, null, true)]
    [InlineData("inherit", 1, 1, true)]
    [InlineData("AutoAssign", 720, 20, true)]
    [InlineData("selfservice", null, null, true)]
    [InlineData("Nonsense", null, null, false)]
    [InlineData(null, 0, null, false)]
    [InlineData(null, 721, null, false)]
    [InlineData(null, null, 0, false)]
    [InlineData(null, null, 21, false)]
    public void Settings_Check_AcceptsOnlyKnownStrategiesAndRanges(string? strategy, int? hours, int? attempts, bool valid) =>
        TaskSettings.Check(strategy, hours, attempts).IsSuccess.Should().Be(valid);

    [Theory(Timeout = 60_000)]
    [InlineData(AssignmentStrategy.None, false, false)]
    [InlineData(AssignmentStrategy.SelfService, false, true)]
    [InlineData(AssignmentStrategy.AutoAssign, true, false)]
    [InlineData(AssignmentStrategy.Moderated, true, false)]
    [InlineData(AssignmentStrategy.SelfOrModerated, true, true)]
    public void Strategy_SaysWhoMayProposeAndWhoMayTake(AssignmentStrategy strategy, bool proposal, bool selfService)
    {
        TaskSettings.AllowsProposal(strategy).Should().Be(proposal);
        TaskSettings.AllowsSelfService(strategy).Should().Be(selfService);
    }

    private static TaskAssignment InState(TaskState state)
    {
        var task = TaskAssignment.Propose(Guid.NewGuid(), Guid.NewGuid(), TaskType.DiagnosticReview, Guid.NewGuid(), Guid.NewGuid(), null, null, Now);
        var actor = Guid.NewGuid();
        switch (state)
        {
            case TaskState.Accepted:
                task.Apply(TaskAction.Accept, actor, null, Now);
                break;
            case TaskState.Completed:
                task.Apply(TaskAction.Accept, actor, null, Now);
                task.Apply(TaskAction.Complete, actor, null, Now);
                break;
            case TaskState.Declined:
                task.Apply(TaskAction.Decline, actor, null, Now);
                break;
            case TaskState.Expired:
                task.Apply(TaskAction.Expire, null, null, Now);
                break;
            case TaskState.Returned:
                task.Apply(TaskAction.Accept, actor, null, Now);
                task.Apply(TaskAction.Return, actor, "r", Now);
                break;
            case TaskState.Cancelled:
                task.Apply(TaskAction.Cancel, actor, null, Now);
                break;
        }

        return task;
    }
}

// TASK1b: the server's proposal and the two new bell kinds.
public sealed class AutoProposalTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

    [Fact(Timeout = 60_000)]
    public void ProposeAuto_IsAProposalOfTheServer_NoAssigner_WithTheDeadlineAndTheAttempt()
    {
        var task = TaskAssignment.ProposeAuto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2, Now.AddHours(24), Now);

        task.Should().BeEquivalentTo(new { Type = TaskType.DiagnosticReview, Mode = TaskMode.Auto, State = TaskState.Proposed, AssignerId = (Guid?)null, Attempt = 2, DeadlineOn = (DateTimeOffset?)Now.AddHours(24), AcceptedOn = (DateTimeOffset?)null });
        task.IsOpen.Should().BeTrue();
        task.Apply(TaskAction.Expire, null, null, Now.AddHours(25)).IsSuccess.Should().BeTrue();
        task.State.Should().Be(TaskState.Expired);
        task.ClosedById.Should().BeNull("an expiry is nobody's act");
    }

    [Theory(Timeout = 60_000)]
    [InlineData(NotificationKind.TaskCancelled, "task.cancelled")]
    [InlineData(NotificationKind.TaskUnassigned, "task.unassigned")]
    public void NewTaskKinds_HaveAFixedSubject_AndAreTaskKinds(NotificationKind kind, string subject)
    {
        Notification.TaskSubject(kind).Should().Be(subject);
        Notification.IsTaskKind(kind).Should().BeTrue();
        Notification.TaskEvent(Guid.NewGuid(), kind, Guid.NewGuid(), null, Guid.NewGuid(), Now).Subject.Should().Be(subject);
    }

    [Fact(Timeout = 60_000)]
    public void EveryTaskKind_HasASubject_AndNothingElseIsATaskKind()
    {
        foreach (var kind in Enum.GetValues<NotificationKind>())
        {
            var isTask = kind.ToString().StartsWith("Task", StringComparison.Ordinal);
            Notification.IsTaskKind(kind).Should().Be(isTask, kind.ToString());
            if (isTask)
            {
                Notification.TaskSubject(kind).Should().StartWith("task.");
            }
        }
    }
}
