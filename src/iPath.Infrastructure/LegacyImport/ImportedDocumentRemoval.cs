using iPath.Domain.Cases;
using iPath.Infrastructure.Persistence;

namespace iPath.Infrastructure.LegacyImport;

public static class ImportedDocumentRemoval
{
    // Forces the case row into the save so the audit stamp (ModifiedOn) moves even when the case was edited here since the
    // import and its ImportedOn does not change.
    public static void MarkCaseChanged(this AppDbContext db, Case @case, DateTimeOffset now)
    {
        @case.DocumentsChangedByImport(now);
        db.Entry(@case).Property(c => c.ImportedOn).IsModified = true;
    }
}
