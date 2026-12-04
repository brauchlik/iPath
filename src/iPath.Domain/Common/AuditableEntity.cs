namespace iPath.Domain.Common;

// The audit fields are written by the persistence layer on save, never by domain code.
public abstract class AuditableEntity(Guid id) : Entity(id), IAuditable
{
    public DateTimeOffset CreatedOn { get; private set; }

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset ModifiedOn { get; private set; }

    public string ModifiedBy { get; private set; } = string.Empty;
}
