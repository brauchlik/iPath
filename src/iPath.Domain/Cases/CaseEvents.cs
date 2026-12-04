using iPath.Domain.Common;

namespace iPath.Domain.Cases;

public sealed record CaseCreated(Guid CaseId, Guid GroupId, Guid OwnerId, DateTimeOffset OccurredOn) : IDomainEvent;

// Reason: only for Removed.
public sealed record CaseStateChanged(Guid CaseId, CaseState OldState, CaseState NewState, string? Reason, DateTimeOffset OccurredOn)
    : IDomainEvent;

public sealed record CommentPosted(Guid CommentId, Guid CaseId, Guid AuthorId, DateTimeOffset OccurredOn) : IDomainEvent;

// Fields: the names of the fields that changed, never their values (case content). BlindOpinions: the new value of the
// option when it changed (a setting, not content), otherwise null.
public sealed record CaseEdited(Guid CaseId, IReadOnlyList<string> Fields, DateTimeOffset OccurredOn, bool? BlindOpinions = null) : IDomainEvent;

public sealed record CaseDiscarded(Guid CaseId, Guid GroupId, int ImageCount, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseImageAdded(Guid CaseId, Guid ImageId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseImageRemoved(Guid CaseId, Guid ImageId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseFolderAdded(Guid CaseId, Guid FolderId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseFolderRemoved(Guid CaseId, Guid FolderId, DateTimeOffset OccurredOn) : IDomainEvent;

// F1: the command line moved an existing document to another kind after running the classifier over its file (Via, Operator).
public sealed record DocumentReclassified(Guid CaseId, Guid DocumentId, CaseDocumentKind From, CaseDocumentKind To, DateTimeOffset OccurredOn, string Via, string Operator) : IDomainEvent;

// V1a: the title or description of a stored file changed. Fields: their names, never the values (case content).
public sealed record CaseDocumentEdited(Guid CaseId, Guid DocumentId, IReadOnlyList<string> Fields, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseImagesReordered(Guid CaseId, Guid? CoverImageId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseTrashed(Guid CaseId, Guid GroupId, Guid OwnerId, int ImageCount, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CasePurged(Guid CaseId, Guid GroupId, Guid OwnerId, int ImageCount, DateTimeOffset OccurredOn) : IDomainEvent;

// Count: how many opinions of others the reveal returned.
public sealed record HiddenOpinionsRevealed(Guid CaseId, int Count, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommentEdited(Guid CommentId, Guid CaseId, DateTimeOffset OccurredOn, bool TextChanged = true, bool MorphologyChanged = false, bool AnswersChanged = false) : IDomainEvent;

public sealed record CommentLocked(Guid CommentId, Guid CaseId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CommentRemoved(Guid CommentId, Guid CaseId, CommentRemover RemovedBy, DateTimeOffset OccurredOn) : IDomainEvent;

// The questionnaire and its version number only, never the answers (case content).
public sealed record CaseResponseSaved(Guid CaseId, Guid QuestionnaireId, int VersionNumber, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record CaseResponseRemoved(Guid CaseId, Guid QuestionnaireId, DateTimeOffset OccurredOn) : IDomainEvent;
