namespace iPath.Domain.Common;

// The four audit fields, written by the persistence layer on save, never by domain code.
public interface IAuditable
{
    DateTimeOffset CreatedOn { get; }

    string CreatedBy { get; }

    DateTimeOffset ModifiedOn { get; }

    string ModifiedBy { get; }
}
