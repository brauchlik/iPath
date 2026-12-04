using iPath.Application.Abstractions;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

// Once the takeover window has ended (GoLive + TakeoverWindowMonths): every imported account nobody took over loses its
// wrapped legacy password, and an active one is disabled (User.ExpireTakeover). Through the entities, so each account
// gets its audit entry and a new concurrency stamp: a login racing the cleanup fails its save and is run again on the
// disabled account. The legacy login row stays.
internal sealed class LegacyTakeoverCleanup(LegacyImportSettings settings, TimeProvider time, ILogger<LegacyTakeoverCleanup> logger) : IDailyCleanup
{
    private const int BatchSize = 500;
    private const int MaxConflictRetries = 3;

    public string Name => "LegacyTakeover";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        if (settings.TakeoverWindowEnd is not { } end)
        {
            logger.LogInformation("Legacy takeover cleanup: no go-live date configured, the takeover window is open");
            return;
        }

        if (time.GetUtcNow() < end)
        {
            logger.LogInformation("Legacy takeover cleanup: the takeover window is open until {WindowEnd}", end);
            return;
        }

        var db = services.GetRequiredService<AppDbContext>();
        var clock = services.GetRequiredService<IOperationClock>();
        var expired = 0;
        var conflicts = 0;

        // Keyset paging: every account is visited once, so the loop ends whatever ExpireTakeover does with a row.
        var after = Guid.Empty;
        while (true)
        {
            var from = after;
            var batch = await db.Users
                .Where(u => u.Id.CompareTo(from) > 0
                    && u.ImportedOn != null
                    && u.TakenOverOn == null
                    && (u.Status == AccountStatus.Active || u.LegacyPasswordHash != null))
                .OrderBy(u => u.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var user in batch)
            {
                user.ExpireTakeover(clock.UtcNow);
            }

            try
            {
                await db.SaveChangesAsync(ct);
                expired += batch.Count;
                after = batch[^1].Id;
            }
            catch (DbUpdateConcurrencyException) when (++conflicts <= MaxConflictRetries)
            {
                // Someone changed one of these accounts meanwhile (most likely took it over): read the same page again.
            }

            db.ChangeTracker.Clear();
        }

        logger.LogInformation("Legacy takeover cleanup expired {Count} imported accounts", expired);
    }
}
