namespace iPath.Domain.Common;

// Anything that raises domain events; the persistence layer turns them into audit entries on save. Entity implements
// it, and so does the account, which cannot derive from Entity (its base class is Identity's user).
public interface IHasDomainEvents
{
    IReadOnlyList<IDomainEvent> DomainEvents { get; }

    void ClearDomainEvents();
}
