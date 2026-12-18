using iPath.Domain.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.TaskAssignments;

namespace iPath.Domain.Communities;

public sealed record CommunityCreated(Guid CommunityId, string Name, string Slug, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommunityEdited(Guid CommunityId, IReadOnlyList<CommunityFieldChange> Changes, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MemberAdded(Guid CommunityId, Guid UserId, CommunityRole Role, DateTimeOffset OccurredOn) : IDomainEvent;

// A community admin named an address no account has. AddressHash: SHA-256 of the normalized address, so repeated
// probes can be seen without the audit holding the address.
public sealed record MemberLookupFailed(Guid CommunityId, string AddressHash, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MemberRemoved(Guid CommunityId, Guid UserId, CommunityRole Role, DateTimeOffset OccurredOn) : IDomainEvent;

// Member to Admin (appointed) or Admin to Member (removed as admin, still a member).
public sealed record MemberRoleChanged(
    Guid CommunityId,
    Guid UserId,
    CommunityRole OldRole,
    CommunityRole NewRole,
    DateTimeOffset OccurredOn) : IDomainEvent;

// CommunityId null: the general terms.
public sealed record TermsVersionCreated(Guid TermsVersionId, Guid? CommunityId, int Version, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record DefaultCommunityChanged(Guid? OldCommunityId, Guid? NewCommunityId, DateTimeOffset OccurredOn) : IDomainEvent;

// Reopened: the user applied again after leaving; the same application row is pending again.
public sealed record ApplicationSubmitted(Guid ApplicationId, Guid CommunityId, Guid UserId, bool Reopened, DateTimeOffset OccurredOn) : IDomainEvent;

// MembershipCreated false: the applicant was a member already, and the grant only closed the application. Via: null
// for a grant; AddMember or SetRole when that admin command made the user a member and so closed the application.
public sealed record ApplicationGranted(Guid ApplicationId, Guid CommunityId, Guid UserId, bool MembershipCreated, string? Via, DateTimeOffset OccurredOn)
    : IDomainEvent;

// CommunityId null: the general terms.
public sealed record TermsAccepted(Guid UserId, Guid TermsVersionId, Guid? CommunityId, int Version, DateTimeOffset OccurredOn) : IDomainEvent;

// Who banned comes from the audit entry's actor; the reason stays on the row.
public sealed record MemberBanned(Guid CommunityId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MemberBanReasonChanged(Guid CommunityId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MemberUnbanned(Guid CommunityId, Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommunityCommentTypeChanged(Guid CommunityId, CommentType Type, bool? Active, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommunityGeneralFormChanged(Guid CommunityId, Guid? Old, Guid? New, DateTimeOffset OccurredOn) : IDomainEvent;

// S1: the names of the changed system settings, and the new read-only state when that was one of them. Never a text.
public sealed record SystemSettingsChanged(IReadOnlyList<string> Fields, bool? ReadOnly, DateTimeOffset OccurredOn) : IDomainEvent;

// E1: the names of the changed outgoing mail settings ("Password" is a name, never a value or a length) and the old and new host (not a secret).
public sealed record MailSettingsChanged(IReadOnlyList<string> Fields, string? OldHost, string? NewHost, DateTimeOffset OccurredOn) : IDomainEvent;

// GOOGLE1: which provider ("google", "oidc"), the names of the changed fields ("Secret" is a name, never a value) and the new enabled state. No client id, authority or secret.
public sealed record SignInProviderChanged(string Provider, IReadOnlyList<string> Fields, bool Enabled, DateTimeOffset OccurredOn) : IDomainEvent;

// PUSH1: field names and the switch only; never the project id or the key.
public sealed record PushSettingsChanged(IReadOnlyList<string> Fields, bool Enabled, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MailSendingPaused(DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record MailSendingResumed(DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommunityMorphologyChanged(Guid CommunityId, CommentType Type, bool? On, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommunityValueSetChanged(Guid CommunityId, ValueSetKind Kind, string? ValueSet, DateTimeOffset OccurredOn) : IDomainEvent;

// Ids only: the owner, the usage and the questionnaires now linked, in offer order.
public sealed record CommunityQuestionnaireLinksChanged(Guid CommunityId, QuestionnaireUsage Usage, IReadOnlyList<Guid> QuestionnaireIds, DateTimeOffset OccurredOn)
    : IDomainEvent;

// QCOMM1: the community's own text for one questionnaire: the mode (null: global) and the languages that have a template of their own; never the texts.
public sealed record CommunityQuestionnaireTextChanged(Guid CommunityId, Guid QuestionnaireId, QuestionnaireTextMode? TextMode, IReadOnlyList<string> TemplateLanguages, DateTimeOffset OccurredOn)
    : IDomainEvent;

// TASK1a: the strategy and the two numbers the community set (null: the default).
public sealed record CommunityTaskSettingsChanged(Guid CommunityId, AssignmentStrategy? Strategy, int? TimeoutHours, int? MaxAttempts, DateTimeOffset OccurredOn) : IDomainEvent;

// WSI1: a command (reclassify-files) switched Slide Scan upload on for a community whose property was absent, because a document of the community became a Wsi. Ids and the operator only.
public sealed record CommunitySlideScanSwitchedOn(Guid CommunityId, DateTimeOffset OccurredOn, string Via, string Operator) : IDomainEvent;
