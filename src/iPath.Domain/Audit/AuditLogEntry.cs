namespace iPath.Domain.Audit;

// Append-only: an entry is never modified, so it carries its own who/when instead of the auditable save fields.
public sealed class AuditLogEntry
{
    public AuditLogEntry(
        Guid id,
        DateTimeOffset occurredOn,
        string userId,
        string action,
        string objectType,
        string objectId,
        string payload)
    {
        Id = id;
        OccurredOn = occurredOn;
        UserId = userId;
        Action = action;
        ObjectType = objectType;
        ObjectId = objectId;
        Payload = payload;
    }

    public Guid Id { get; private set; }

    public DateTimeOffset OccurredOn { get; private set; }

    public string UserId { get; private set; }

    public string Action { get; private set; }

    public string ObjectType { get; private set; }

    public string ObjectId { get; private set; }

    public string Payload { get; private set; }
}
