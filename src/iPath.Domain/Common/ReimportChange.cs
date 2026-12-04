namespace iPath.Domain.Common;

// What a legacy re-import did to a row it wrote earlier. Restored: the row had been removed in iPath and is back.
public enum ReimportChange
{
    Unchanged,
    Updated,
    Restored,
}
