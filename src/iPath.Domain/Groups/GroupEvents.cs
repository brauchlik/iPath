using iPath.Domain.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.TaskAssignments;

namespace iPath.Domain.Groups;

public sealed record GroupCreated(Guid GroupId, Guid CommunityId, string Name, GroupMembershipMode MembershipMode, DateTimeOffset OccurredOn)
    : IDomainEvent;

public sealed record GroupRenamed(Guid GroupId, string Old, string New, DateTimeOffset OccurredOn) : IDomainEvent;

// Only that the description changed, never its text.
public sealed record GroupDescriptionChanged(Guid GroupId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupBlindOpinionsChanged(Guid GroupId, BlindOpinionsMode Old, BlindOpinionsMode New, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupMemberAdded(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupMemberRemoved(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupModeratorAssigned(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupModeratorUnassigned(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// Who banned comes from the audit entry's actor; the reason stays on the row.
public sealed record GroupMemberBanned(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// Only that the reason changed, never its text; who changed it comes from the audit entry's actor.
public sealed record GroupMemberBanReasonChanged(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupMemberUnbanned(Guid GroupId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupConsultantChanged(Guid GroupId, Guid UserId, bool Consultant, DateTimeOffset OccurredOn) : IDomainEvent;

// The template text is case content (a group's wording); the audit entry carries no text.
public sealed record GroupCaseTemplateChanged(Guid GroupId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupCommentTypeChanged(Guid GroupId, CommentType Type, bool? Active, DateTimeOffset OccurredOn) : IDomainEvent;

// The count only; the values themselves are in the group's settings.
public sealed record GroupCaseTypesChanged(Guid GroupId, int Count, DateTimeOffset OccurredOn) : IDomainEvent;

// The toggle only (null = inherit); the value set event carries the chosen id, which is a file name, not content.
public sealed record GroupMorphologyChanged(Guid GroupId, CommentType Type, bool? On, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupValueSetChanged(Guid GroupId, ValueSetKind Kind, string? ValueSet, DateTimeOffset OccurredOn) : IDomainEvent;

// Ids only: the owner, the usage and the questionnaires now linked, in offer order (empty: back to the community's).
public sealed record GroupQuestionnaireLinksChanged(Guid GroupId, QuestionnaireUsage Usage, IReadOnlyList<Guid> QuestionnaireIds, DateTimeOffset OccurredOn)
    : IDomainEvent;

// TASK1a: the strategy and the two numbers the group set (null: inherit).
public sealed record GroupCaseAssistChanged(Guid GroupId, bool On, string? Model, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record GroupTaskSettingsChanged(Guid GroupId, AssignmentStrategy? Strategy, int? TimeoutHours, int? MaxAttempts, DateTimeOffset OccurredOn) : IDomainEvent;

// WSI1: the group's own Slide Scan upload switch (null = as the community).
public sealed record GroupSlideScanChanged(Guid GroupId, bool? Old, bool? New, DateTimeOffset OccurredOn) : IDomainEvent;

// CFIELD1: the group's own "show case type" / "show subtitle" switch (Field names it; null = as the community).
public sealed record GroupCaseFieldChanged(Guid GroupId, string Field, bool? Old, bool? New, DateTimeOffset OccurredOn) : IDomainEvent;
