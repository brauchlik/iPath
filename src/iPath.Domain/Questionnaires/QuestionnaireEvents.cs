using iPath.Domain.Common;

namespace iPath.Domain.Questionnaires;

public sealed record QuestionnaireCreated(Guid QuestionnaireId, string FhirId, string Name, QuestionnaireUsage Usage, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record QuestionnaireVersionAdded(Guid QuestionnaireId, int Number, bool IdRewritten, DateTimeOffset OccurredOn) : IDomainEvent;

// Fields: the names of the settings that changed.
public sealed record QuestionnaireSettingsChanged(Guid QuestionnaireId, IReadOnlyList<string> Fields, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record QuestionnaireActiveChanged(Guid QuestionnaireId, bool Active, DateTimeOffset OccurredOn) : IDomainEvent;
