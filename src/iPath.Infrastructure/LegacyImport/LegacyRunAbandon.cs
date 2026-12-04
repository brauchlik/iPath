using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.LegacyImport;

// The command-line runs (no job, no starting user) that were left unfinished by a failure or Ctrl+C. They block the /dev
// import of their group and are resumed by the next command-line run; abandoning one ends it where it stopped, and the next
// run of the group starts fresh. Counts only: the caller never learns a name. Throws DbUpdateConcurrencyException when a
// run changed while it was being abandoned (another process is still working on it).
public sealed class LegacyRunAbandon(AppDbContext db, TimeProvider time)
{
    public async Task<int> AbandonAsync(int? legacyGroupId, string startedBy, CancellationToken ct)
    {
        var runs = await db.LegacyImportRuns
            .Where(r => r.FinishedOn == null && r.StartedBy == Guid.Empty && (legacyGroupId == null || r.LegacyGroupId == legacyGroupId))
            .Where(r => !db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id))
            .ToListAsync(ct);
        if (runs.Count == 0)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        foreach (var run in runs)
        {
            run.Abandon(now);
        }

        db.Record(new LegacyRunsAbandoned(Guid.CreateVersion7(now), startedBy, runs.Select(r => r.Id).ToList(), now));
        await db.SaveChangesAsync(ct);
        return runs.Count;
    }
}
