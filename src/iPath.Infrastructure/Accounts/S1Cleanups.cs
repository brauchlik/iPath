using iPath.Application.Abstractions;
using iPath.Application.Admin;
using iPath.Application.Audit;
using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Accounts;

// S1 (rules Q1, Q3): the trashed drafts whose trashing is older than the system setting "Keep deleted drafts" go for good, through the
// same code as the admin's purge (files after the commit, an audit entry each). Live drafts, published cases and drafts inside the
// window are never touched. The days are read on each run; no row means the default.
internal sealed class DraftPurgeCleanup(TimeProvider time, ILogger<DraftPurgeCleanup> logger) : IDailyCleanup
{
    private const int BatchSize = 100;
    private const int MaxConflictRetries = 3;

    public string Name => "DraftPurge";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var clock = services.GetRequiredService<IOperationClock>();
        var days = (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.DraftRetentionDays ?? SystemSettings.DefaultDraftRetentionDays;
        var cutoff = time.GetUtcNow() - TimeSpan.FromDays(days);
        var purged = 0;
        var conflicts = 0;
        while (true)
        {
            var batch = await db.Cases
                .Where(c => c.State == CaseState.Draft && c.TrashedOn != null && c.TrashedOn < cutoff)
                .OrderBy(c => c.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }

            var removed = 0;
            foreach (var draft in batch)
            {
                var done = await DraftPurge.PurgeAsync(db, draft, clock.UtcNow, ct);
                removed += done.IsSuccess ? 1 : 0;
            }

            if (removed == 0)
            {
                break;
            }

            try
            {
                await db.SaveChangesAsync(ct);
                purged += removed;
            }
            catch (DbUpdateConcurrencyException) when (++conflicts <= MaxConflictRetries)
            {
                // A sender restored one of these drafts meanwhile: read the page again.
            }

            db.ChangeTracker.Clear();
        }

        logger.LogInformation("Draft purge removed {Count} trashed drafts older than {Days} days", purged, days);
    }
}

// S1 (rules Q2, Q3): audit rows older than the system setting "Keep the event log" go; younger rows and everything else stay. The one
// kind that is also state stays: a manager's reveal of a blind case's opinions (Comments.RevealedAsync reads it to decide what the
// manager sees), so retention never changes who sees what.
internal sealed class AuditRetentionCleanup(TimeProvider time, ILogger<AuditRetentionCleanup> logger) : IDailyCleanup
{
    public string Name => "AuditRetention";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var days = (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.EventLogRetentionDays ?? SystemSettings.DefaultEventLogRetentionDays;
        var cutoff = time.GetUtcNow() - TimeSpan.FromDays(days);
        var deleted = await db.Set<AuditLogEntry>().Where(e => e.OccurredOn < cutoff && e.Action != DomainEventMappings.HiddenOpinionsRevealedAction).ExecuteDeleteAsync(ct);
        logger.LogInformation("Audit retention deleted {Count} entries older than {Days} days", deleted, days);
    }
}
