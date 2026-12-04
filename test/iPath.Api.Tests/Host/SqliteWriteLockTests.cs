using System.Data.Common;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.Data.Sqlite;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Host;

// SQLITELOCK1, Sqlite only: one writer at a time. A writer that finds the write lock taken waits for the busy timeout;
// a write transaction that has already read cannot wait (Sqlite fails its lock upgrade at once), so it must take the lock
// when it begins. A busy database is never a reason to fail a queued job for good.
public sealed class SqliteWriteLockTests
{
    private static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SqliteApiFactory Host() => new()
    {
        ExtraSettings = new Dictionary<string, string> { ["Database:SqliteBusyTimeoutSeconds"] = ((int)BusyTimeout.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) },
    };

    // A transaction that read and then writes, while another connection commits a write in between: with BEGIN IMMEDIATE the
    // other writer waits for the transaction; with a deferred BEGIN it commits first and the upgrade of the first fails.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Transaction_ReadsThenWritesWhileAnotherConnectionWrites_BothSucceedOneAfterTheOther()
    {
        await using var host = Host();
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        _ = host.Services;
        var (first, second) = (Name("first"), Name("second"));
        Task other;

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            _ = await db.Communities.CountAsync(Ct);

            other = Task.Run(() => host.SaveAsync(c => c.Communities.Add(Community.Create(Guid.CreateVersion7(), TestCommunities.Values(second), host.Time.GetUtcNow()).Value), Ct), Ct);
            await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(1.5), Ct));

            db.Communities.Add(Community.Create(Guid.CreateVersion7(), TestCommunities.Values(first), host.Time.GetUtcNow()).Value);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await other.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        (await host.WithDbContextAsync(db => db.Communities.CountAsync(c => c.Name == first || c.Name == second, Ct))).Should().Be(2);
    }

    // The worker's claim waits for a lock that is released within the busy timeout, and the job then runs once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_WriteLockHeldBriefly_ClaimWaitsAndTheJobRunsOnce()
    {
        await using var host = Host();
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var id = await QueueFutureMailAsync(host, "brief");

        await using var lockHolder = await HoldWriteLockAsync(host);
        _ = Task.Run(() => host.Time.Advance(TimeSpan.FromMinutes(11)), Ct);
        await Task.Delay(BusyTimeout / 2, Ct);
        await lockHolder.ReleaseAsync();

        var mail = await host.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, TimeSpan.FromSeconds(30), Ct);
        mail.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
    }

    // The lock is held past the busy timeout, so the claim of a queued job fails with "database is locked". That is not the
    // job's fault: it stays queued, and runs when the next poll finds the database free. (The lock is let go while the
    // worker's failure handling is still waiting for it, which is when a job used to be failed for good.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_WriteLockHeldPastTheBusyTimeout_JobStaysQueuedAndRunsAfterTheRelease()
    {
        await using var host = Host();
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var id = await QueueFutureMailAsync(host, "long");

        await using var lockHolder = await HoldWriteLockAsync(host);
        _ = Task.Run(() => host.Time.Advance(TimeSpan.FromMinutes(11)), Ct);
        await Task.Delay(BusyTimeout * 1.5, Ct);
        await lockHolder.ReleaseAsync();
        (await host.FindMailAsync(id, Ct))!.Status.Should().Be(JobStatus.Queued, "a busy database does not fail the job");

        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(30);
        MailMessage? mail;
        do
        {
            host.Time.Advance(ApiFactory.PollInterval);
            mail = await host.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, TimeSpan.FromSeconds(1), Ct);
        }
        while (mail!.Status is not (JobStatus.Succeeded or JobStatus.Failed) && TimeProvider.System.GetUtcNow() < deadline);

        mail.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
    }

    private static string Name(string part) => $"Lock {part} {Guid.NewGuid():N}";

    // A mail that is not due for ten minutes: the worker finds nothing, until the test moves the clock.
    private static async Task<Guid> QueueFutureMailAsync(ApiFactory host, string part)
    {
        _ = host.Services;
        var mail = ApiFactory.NewMail(Mailpit.Recipient(part), host.Time.GetUtcNow().AddMinutes(10));
        await host.SaveAsync(db => db.Add(mail), Ct);
        return mail.Id;
    }

    private static async Task<LockHolder> HoldWriteLockAsync(ApiFactory host)
    {
        var connectionString = await host.WithDbContextAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(Ct);
        var holder = new LockHolder(connection);
        await holder.ExecuteAsync("BEGIN IMMEDIATE");
        return holder;
    }

    private sealed class LockHolder(SqliteConnection connection) : IAsyncDisposable
    {
        private bool _released;

        public async Task ExecuteAsync(string sql)
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task ReleaseAsync()
        {
            if (!_released)
            {
                _released = true;
                await ExecuteAsync("COMMIT");
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_released)
            {
                _released = true;
                await ExecuteAsync("ROLLBACK");
            }

            await connection.DisposeAsync();
        }
    }
}
