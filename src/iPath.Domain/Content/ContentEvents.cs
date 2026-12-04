using iPath.Domain.Common;

namespace iPath.Domain.Content;

// Never a text: the id and the title of a news item (public anyway), the name of a page.
public sealed record NewsChanged(Guid NewsId, string Action, string Title, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record PageChanged(Guid PageId, string Action, string Name, DateTimeOffset OccurredOn) : IDomainEvent;
