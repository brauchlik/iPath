using iPath.Domain.ApiTokens;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.ApiTokens;

public enum ApiTokenUse
{
    Read,
    Write,
    Refused,
}

// TOKEN3: the use counters of the API tokens, kept in memory on the request path (a dictionary under a lock, no database access) and written to
// ApiTokenUsageDay by ApiTokenUsageFlush every minute and at shutdown. Per token and UTC day: reads (GET, HEAD), writes (every other method) and refused
// (401, 403, 429), by the status the request ended with. One process (ADR 0001), like the throttle and the "Used" gate; a crash or a kill loses at most the
// counts of the last minute.
public sealed class ApiTokenUsageCounter(TimeProvider time)
{
    private readonly Dictionary<(Guid Token, DateOnly Day), ApiTokenUsageDay> _pending = [];
    private readonly Lock _lock = new();

    // What a request counts as: a refusal by its final status, else a read or a write by its method.
    public static ApiTokenUse Classify(string method, int status) =>
        status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests ? ApiTokenUse.Refused
        : HttpMethods.IsGet(method) || HttpMethods.IsHead(method) ? ApiTokenUse.Read
        : ApiTokenUse.Write;

    public void Count(Guid tokenId, ApiTokenUse use)
    {
        lock (_lock)
        {
            Add(new ApiTokenUsageDay
            {
                TokenId = tokenId,
                Day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime),
                Reads = use == ApiTokenUse.Read ? 1 : 0,
                Writes = use == ApiTokenUse.Write ? 1 : 0,
                Refused = use == ApiTokenUse.Refused ? 1 : 0,
            });
        }
    }

    public void Count(Guid tokenId, string method, int status) => Count(tokenId, Classify(method, status));

    // The requests not yet written.
    public int PendingRequests
    {
        get
        {
            lock (_lock)
            {
                return _pending.Values.Sum(p => p.Reads + p.Writes + p.Refused);
            }
        }
    }

    // Everything counted so far; the counter starts again from zero. A batch that could not be written is handed back with Return.
    public IReadOnlyList<ApiTokenUsageDay> Take()
    {
        lock (_lock)
        {
            var batch = _pending.Values.ToList();
            _pending.Clear();
            return batch;
        }
    }

    public void Return(ApiTokenUsageDay batch)
    {
        lock (_lock)
        {
            Add(batch);
        }
    }

    private void Add(ApiTokenUsageDay add)
    {
        if (_pending.TryGetValue((add.TokenId, add.Day), out var current))
        {
            current.Reads += add.Reads;
            current.Writes += add.Writes;
            current.Refused += add.Refused;
        }
        else
        {
            _pending[(add.TokenId, add.Day)] = add;
        }
    }
}

// Writes the counted use to the table: per token and day one set-based "add to the row" update, and a new row when there is none yet. The flush is the
// only writer of the table and runs one at a time, so no two writers race on a new row. A row that cannot be written is handed back to the counter for the
// next minute, except for a token that is gone (deleted with its account): that count is dropped.
public sealed class ApiTokenUsageFlush(IServiceScopeFactory scopes, ApiTokenUsageCounter counter, ILogger<ApiTokenUsageFlush> logger)
{
    private readonly SemaphoreSlim _one = new(1, 1);

    // The number of rows written.
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var written = 0;
            foreach (var row in counter.Take())
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    await WriteAsync(db, row, ct);
                    written++;
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    await GiveBackAsync(row, e);
                }
            }

            return written;
        }
        finally
        {
            _one.Release();
        }
    }

    private static async Task WriteAsync(AppDbContext db, ApiTokenUsageDay row, CancellationToken ct)
    {
        var updated = await db.ApiTokenUsage
            .Where(u => u.TokenId == row.TokenId && u.Day == row.Day)
            .ExecuteUpdateAsync(
                s => s.SetProperty(u => u.Reads, u => u.Reads + row.Reads)
                    .SetProperty(u => u.Writes, u => u.Writes + row.Writes)
                    .SetProperty(u => u.Refused, u => u.Refused + row.Refused),
                ct);
        if (updated == 0)
        {
            db.ApiTokenUsage.Add(new ApiTokenUsageDay { TokenId = row.TokenId, Day = row.Day, Reads = row.Reads, Writes = row.Writes, Refused = row.Refused });
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task GiveBackAsync(ApiTokenUsageDay row, Exception error)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!await db.ApiTokens.AnyAsync(t => t.Id == row.TokenId, CancellationToken.None))
            {
                return;
            }
        }
        catch (Exception)
        {
            // The database is not reachable: keep the count.
        }

        counter.Return(row);
        logger.LogWarning("The use counts of an API token could not be written ({ExceptionType}); the next run tries again", error.GetType().Name);
    }
}

// The minute timer, and the last flush when the host stops (a plain shutdown loses nothing). A separate type so that the tests, which flush by hand on
// a fake clock, can leave the timer out.
public sealed class ApiTokenUsageHost(ApiTokenUsageFlush flush, TimeProvider time, ILogger<ApiTokenUsageHost> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await RunAsync(CancellationToken.None);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await flush.FlushAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "The API token use flush failed");
        }
    }
}

// Daily cleanup (the job host the other cleanups use): use counts older than 400 days.
internal sealed class ApiTokenUsageCleanup(TimeProvider time, ILogger<ApiTokenUsageCleanup> logger) : IDailyCleanup
{
    public string Name => "ApiTokenUsage";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var oldest = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-ApiTokenUsageDay.RetentionDays);
        var deleted = await db.ApiTokenUsage.Where(u => u.Day < oldest).ExecuteDeleteAsync(ct);
        logger.LogInformation("API token use cleanup deleted {Count} day rows older than {Days} days", deleted, ApiTokenUsageDay.RetentionDays);
    }
}
