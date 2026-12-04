using iPath.Application.Abstractions;
using iPath.Application.LegacyImport;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Persistence;

namespace iPath.Infrastructure.LegacyImport;

// Scoped: adds the job row to the same AppDbContext the handler's run row goes to.
public sealed class LegacyImportQueue(AppDbContext db, IOperationClock clock) : ILegacyImportQueue
{
    public void Enqueue(LegacyImportRun run) => db.LegacyGroupImportJobs.Add(LegacyGroupImportJob.For(Guid.CreateVersion7(clock.UtcNow), run, clock.UtcNow));
}
